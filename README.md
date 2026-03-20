# DlqDownloader

A .NET 8 self-contained console tool that **non-destructively downloads all messages** from an Azure Service Bus Dead Letter Queue (DLQ) into a single local JSON file.

Messages are read using `PeekMessages` — nothing is consumed or removed from the queue.

---

## Project Structure

```
DlqDownloader/
├── DlqDownloader.csproj                   # Project file (net8.0, self-contained, single-file)
├── Program.cs                             # All application logic
├── build.cmd                              # One-click publish script for Windows
├── build.sh                               # One-click publish script for Linux/macOS
└── Properties/
    └── PublishProfiles/
        ├── win-x64.pubxml                 # Windows x64 publish profile
        ├── linux-x64.pubxml               # Linux x64 publish profile
        └── osx-x64.pubxml                 # macOS x64 publish profile
```

### Key files

| File | Purpose |
|---|---|
| `DlqDownloader.csproj` | Declares the `net8.0` target, NuGet dependencies (`Azure.Messaging.ServiceBus`, `System.CommandLine`), and default self-contained / single-file publish settings |
| `Program.cs` | Entry point, CLI argument parsing, peek-based message download loop, JSON serialisation, and the `DlqMessageRecord` data model |
| `Properties/PublishProfiles/*.pubxml` | Per-platform publish profiles. Each enables `SelfContained=true`, `PublishSingleFile=true`, and `EnableCompressionInSingleFile=true` |

---

## Prerequisites

- [.NET 8 SDK](https://dotnet.microsoft.com/en-us/download/dotnet/8.0) installed on the **build machine** (not required on the target machine)
- An Azure Service Bus namespace and a connection string with at least **Listen** permission on the relevant queue or topic subscription

---

## Building

All publish commands produce a **single self-contained executable** — no .NET runtime is required on the machine that runs it.

### Windows (win-x64)

```cmd
cd DlqDownloader
build.cmd
```

Or manually:

```cmd
dotnet publish DlqDownloader.csproj /p:PublishProfile=win-x64
```

Output: `publish\win-x64\DlqDownloader.exe`

---

### Linux (linux-x64)

```bash
cd DlqDownloader
chmod +x build.sh
./build.sh
```

Or manually:

```bash
dotnet publish DlqDownloader.csproj /p:PublishProfile=linux-x64
chmod +x publish/linux-x64/DlqDownloader
```

Output: `publish/linux-x64/DlqDownloader`

---

### macOS (osx-x64)

```bash
dotnet publish DlqDownloader.csproj /p:PublishProfile=osx-x64
chmod +x publish/osx-x64/DlqDownloader
```

Output: `publish/osx-x64/DlqDownloader`

---

### Cross-compiling for a different platform

You can build for any supported runtime from any OS by overriding the `RuntimeIdentifier`:

```bash
# Build linux-x64 binary from a Windows machine
dotnet publish DlqDownloader.csproj -r linux-x64 --self-contained true /p:PublishSingleFile=true -c Release
```

---

## Usage

```
DlqDownloader [options]

Options:
  -c, --connection-string <string>   Azure Service Bus connection string  [required]
  -q, --queue <string>               Queue name (mutually exclusive with --topic)
  -t, --topic <string>               Topic name (use together with --subscription)
  -s, --subscription <string>        Subscription name (required when --topic is set)
  -o, --output <file>                Output JSON file path  [default: dlq_messages.json]
  -m, --max-messages <int>           Max messages to download; 0 = all  [default: 0]
  --help                             Show help and exit
```

### Examples

**Download all DLQ messages from a Queue:**

```bash
DlqDownloader.exe \
  --connection-string "Endpoint=sb://my-ns.servicebus.windows.net/;SharedAccessKeyName=RootManageSharedAccessKey;SharedAccessKey=XXXXX" \
  --queue "orders" \
  --output "C:\dlq-export\orders_dlq.json"
```

**Download all DLQ messages from a Topic Subscription:**

```bash
DlqDownloader.exe \
  --connection-string "Endpoint=sb://my-ns.servicebus.windows.net/;..." \
  --topic "events" \
  --subscription "billing-service" \
  --output "./billing_dlq.json"
```

**Limit to the first 200 messages:**

```bash
DlqDownloader.exe \
  --connection-string "Endpoint=sb://..." \
  --queue "payments" \
  --max-messages 200 \
  --output "./payments_dlq_sample.json"
```

**Short-form flags:**

```bash
DlqDownloader.exe -c "Endpoint=sb://..." -q "orders" -o "out.json" -m 500
```

---

## Output Format

The tool writes a JSON array where each element represents one DLQ message.

```json
[
  {
    "sequenceNumber": 12345,
    "messageId": "3fa85f64-5717-4562-b3fc-2c963f66afa6",
    "subject": "OrderCreated",
    "contentType": "application/json",
    "correlationId": "req-abc-123",
    "sessionId": null,
    "deadLetterReason": "MaxDeliveryCountExceeded",
    "deadLetterErrorDescription": "Message lock expired",
    "deadLetterSource": "orders",
    "enqueuedTime": "2026-03-15T10:22:00+00:00",
    "expiresAt": "2026-04-15T10:22:00+00:00",
    "deliveryCount": 10,
    "timeToLive": "30.00:00:00",
    "applicationProperties": {
      "OrderType": "Express",
      "Region": "US-WEST"
    },
    "body": {
      "orderId": "ORD-9999",
      "amount": 149.99,
      "currency": "USD"
    }
  }
]
```

### Body serialisation rules

| Payload type | Serialised as |
|---|---|
| Valid JSON object or array | Inline JSON (not double-encoded) |
| Plain UTF-8 text | JSON string |
| Binary / non-UTF-8 bytes | Base64-encoded string |

---

## Security Notes

- **Read-only**: The tool exclusively uses `PeekMessages`. Messages remain in the DLQ untouched after the download.
- **Minimum permission**: The connection string (or managed identity) only needs the **Listen** claim on the entity.
- **Credentials**: Never hard-code connection strings in scripts. Prefer environment variables or Azure Key Vault references:

  ```bash
  export ASB_CONN="Endpoint=sb://..."
  DlqDownloader -c "$ASB_CONN" -q "orders" -o out.json
  ```

---

## NuGet Dependencies

| Package | Version | Purpose |
|---|---|---|
| `Azure.Messaging.ServiceBus` | 7.18.4 | Azure Service Bus client (peek, receive) |
| `System.CommandLine` | 2.0.0-beta4 | Strongly-typed CLI argument parsing |
