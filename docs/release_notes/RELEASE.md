# Pia next

## Account and encryption

- Update every computer you remove or reject devices from: from 15 December
  2026, Pia servers accept this only from a device that proves it belongs to
  your account, and older versions of Pia cannot.
- Deleting your account and rejecting a device now ask you to confirm it is
  you with your Pia password, plus a code from your authenticator app or a
  recovery code when your account uses two-factor sign-in.
- Signing in to or out of Pia Cloud now asks whether to keep this
  computer's data or clear it. Kept data is uploaded into the account you
  sign in to. Clearing removes chats, history, todos, templates, personas
  and your own AI providers, then restarts Pia; Pia's memory stays.
- When this device is removed from your account or the account is reset,
  the main window now says so and sync stops until you set up encryption
  again. If the server reports an encrypted account as unencrypted, Pia
  pauses sync and asks instead of uploading your data in plain text.
- A computer that lost its encryption keys now signs you out and joins your
  account again as a new device. Settings → Account then offers "Remove the
  previous installation of this computer".

## Agent runs

- An agent run cut off by the credit limit, a lost connection or a fault at
  the AI service now stops at that step and says why. Continue, or a
  message typed in Agent mode, picks it up there and keeps the steps
  already done.
- An agent run now shows as a block in its chat and is still there when you
  open the chat again. Each step lists its tool calls; open one to see its
  input and result. Stop is on the block, and "Check the result" is its
  last row.
- When an agent run in a chat needs your permission for a tool, it asks on
  its block with the same four choices as a chat, and its questions get an
  answer field there. If you are not in the chat, the run waits until you
  answer.
- "Run in background" moved into the menu beside Send as "Run as a
  background task in a new chat", and now works in Chat mode too.

## Assistant

- Click an attached image, in the message box or in a sent message, to
  open it in a full-window viewer with zoom, previous and next, copy and
  "Save image as…".
- Attached files are now sized to the model that answers instead of a fixed
  20,000 characters. A file that does not fit is marked "shortened" and the
  notice says how much arrived; save it to the working directory so Pia can
  read the rest.
- Pia now reads PDFs through @Files and when it opens or searches files
  itself, not only when you drop them into the chat.
- A persona that runs on an AI provider other than Pia Cloud now refuses
  attached images before anything is sent.
- Read aloud now starts after the first sentence instead of after the whole
  answer and no longer speaks markdown symbols. Voice conversation no
  longer pauses inside German ordinals and abbreviations.

## Meetings

- The meeting attendee's status now says when the meeting turned it away or
  nobody let it in from the lobby, instead of showing an error.
- The meeting attendee now stays in the call through Teams reloads and short
  hiccups, keeps transcribing after a reload, and hangs up properly when
  stopped instead of staying behind as a participant.
- Pia no longer takes a spoken refusal such as "I wouldn't want Pia to
  record this" as consent to record. "No problem, Pia can record" still
  counts.

## Memory and routines

- Memory keeps working when the embedding model cannot load: recall answers
  from text search, and new memories are still indexed.
- Vault pages whose sources name a file such as "Meeting #3.txt" are no
  longer archived and rebuilt at every start, and pages are no longer all
  reported as out of date.
- Routines created or edited on a computer west of UTC are no longer
  sometimes left out of sync.

## Privacy and security

- With "Replace personal data with tokens before sending to AI" on, files
  Pia reads and writes keep their exact text: a name or word is no longer
  swapped for a similar one on the way back.
- Phone-number masking no longer hides version numbers, dates and address
  lines, and masks "(+49) …" and "Tel.+49 …" numbers again.
- Pia's file tools no longer reach out to a network share named in a path
  the AI gives them, which could have sent your Windows sign-in to that
  server. The memory tool can no longer delete files outside Pia's memory.
- Desktop sign-ins now show as "Pia desktop" in your Pia server's sign-in
  history.

## MCP servers

- A server's tool list now shows the offered tools first, sorted A–Z, and
  folds the withheld ones into a group that counts them and how many may
  delete.
