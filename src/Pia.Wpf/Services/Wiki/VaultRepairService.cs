using System.IO;
using Microsoft.Extensions.Logging;
using Pia.Infrastructure.Vault;
using Pia.Logging;

namespace Pia.Services.Wiki;

/// <summary>Archives topic pages whose frontmatter no longer parses and drops their ingest state, so they re-synthesize.</summary>
public sealed class VaultRepairService
{
    private const string ArchiveDir = "memory/.archive";
    private static readonly MarkdownVaultParser Parser = new();

    private readonly IVaultStore _store;
    private readonly VaultIndexService _index;
    private readonly IngestStateStore _state;
    private readonly ILogger<VaultRepairService> _logger;

    public VaultRepairService(
        IVaultStore store,
        VaultIndexService index,
        IngestStateStore state,
        ILogger<VaultRepairService> logger)
    {
        _store = store;
        _index = index;
        _state = state;
        _logger = logger;
    }

    /// <summary>Returns the number of pages repaired.</summary>
    public async Task<int> RepairUnparseableTopicPagesAsync(CancellationToken ct = default)
    {
        var poisoned = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in await _store.EnumerateAsync("memory/topics/*.md"))
        {
            ct.ThrowIfCancellationRequested();
            var relative = path.Replace('\\', '/');
            var doc = await _store.ReadAsync(relative);

            // Frontmatter present in the text but absent after parsing = the block did not parse.
            // A page with no block at all is hand-added, not ingest-managed — leave it alone.
            if (doc is not null
                && doc.Frontmatter.Count == 0
                && doc.RawText.TrimStart().StartsWith("---", StringComparison.Ordinal)
                && !ParsesWithoutSourcesLine(doc.RawText))
            {
                poisoned[relative] = doc.RawText;
            }
        }

        if (poisoned.Count == 0)
        {
            return 0;
        }

        foreach (var (relative, rawText) in poisoned)
        {
            var archivePath = await UniqueArchivePathAsync(Path.GetFileName(relative));
            await _store.WriteAtomicAsync(archivePath, rawText);
            await _store.DeleteAsync(relative);
            await _index.RemoveEntryAsync(relative);
            _logger.SensitiveDebug("Vault repair archived unparseable topic page {Path} to {Archive}", relative, archivePath);
        }

        foreach (var entry in await _state.ListAsync())
        {
            if (entry.TouchedPages.Any(p => poisoned.ContainsKey(p.Replace('\\', '/'))))
            {
                await _state.DeleteAsync(entry.SourceRef);
            }
        }

        _logger.LogWarning(
            "Vault repair archived {Count} unparseable topic page(s); their sources will re-ingest",
            poisoned.Count);
        return poisoned.Count;
    }

    // Ingest rewrites the same unquoted sources: line, so archiving such a page would loop at every launch.
    private static bool ParsesWithoutSourcesLine(string rawText)
    {
        var lines = rawText.Replace("\r\n", "\n").Split('\n');
        if (lines[0] != "---")
        {
            return false;
        }

        var kept = new List<string>(lines.Length) { lines[0] };
        var inBlock = true;
        var removed = false;
        for (var i = 1; i < lines.Length; i++)
        {
            if (inBlock && lines[i] == "---")
            {
                inBlock = false;
            }
            else if (inBlock && lines[i].StartsWith("sources:", StringComparison.Ordinal))
            {
                removed = true;
                continue;
            }

            kept.Add(lines[i]);
        }

        return removed && Parser.Parse(string.Join("\n", kept)).Frontmatter.Count > 0;
    }

    // The archive can hold the user's only copy of a hand-written preamble, so an earlier one is never overwritten.
    private async Task<string> UniqueArchivePathAsync(string fileName)
    {
        var stem = Path.GetFileNameWithoutExtension(fileName);
        var extension = Path.GetExtension(fileName);
        var candidate = $"{ArchiveDir}/{fileName}";
        for (var n = 2; await _store.ReadAsync(candidate) is not null; n++)
        {
            candidate = $"{ArchiveDir}/{stem}-{n}{extension}";
        }

        return candidate;
    }
}
