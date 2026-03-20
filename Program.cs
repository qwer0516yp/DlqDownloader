using System.CommandLine;
using System.Text.Json;
using Azure.Messaging.ServiceBus;

namespace DlqDownloader;

internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        // ── CLI argument definitions ──────────────────────────────────────────
        var connectionStringOption = new Option<string>(
            aliases: ["--connection-string", "-c"],
            description: "Azure Service Bus connection string")
        { IsRequired = true };

        var queueOption = new Option<string?>(
            aliases: ["--queue", "-q"],
            description: "Queue name (mutually exclusive with --topic)");

        var topicOption = new Option<string?>(
            aliases: ["--topic", "-t"],
            description: "Topic name (use together with --subscription)");

        var subscriptionOption = new Option<string?>(
            aliases: ["--subscription", "-s"],
            description: "Subscription name (required when --topic is specified)");

        var outputOption = new Option<FileInfo>(
            aliases: ["--output", "-o"],
            description: "Output JSON file path",
            getDefaultValue: () => new FileInfo("dlq_messages.json"));

        var maxMessagesOption = new Option<int>(
            aliases: ["--max-messages", "-m"],
            description: "Maximum number of messages to download (0 = all)",
            getDefaultValue: () => 0);

        var rootCommand = new RootCommand(
            "Downloads all Dead Letter Queue messages from Azure Service Bus to a local JSON file.")
        {
            connectionStringOption,
            queueOption,
            topicOption,
            subscriptionOption,
            outputOption,
            maxMessagesOption
        };

        rootCommand.SetHandler(async (context) =>
        {
            var connectionString = context.ParseResult.GetValueForOption(connectionStringOption)!;
            var queue            = context.ParseResult.GetValueForOption(queueOption);
            var topic            = context.ParseResult.GetValueForOption(topicOption);
            var subscription     = context.ParseResult.GetValueForOption(subscriptionOption);
            var output           = context.ParseResult.GetValueForOption(outputOption)!;
            var maxMessages      = context.ParseResult.GetValueForOption(maxMessagesOption);

            // Validate mutually exclusive options
            if (queue is null && topic is null)
            {
                Console.Error.WriteLine("Error: either --queue or --topic must be specified.");
                context.ExitCode = 1;
                return;
            }
            if (queue is not null && topic is not null)
            {
                Console.Error.WriteLine("Error: --queue and --topic are mutually exclusive.");
                context.ExitCode = 1;
                return;
            }
            if (topic is not null && subscription is null)
            {
                Console.Error.WriteLine("Error: --subscription is required when --topic is specified.");
                context.ExitCode = 1;
                return;
            }

            context.ExitCode = await RunAsync(
                connectionString, queue, topic, subscription, output, maxMessages);
        });

        return await rootCommand.InvokeAsync(args);
    }

    // ── Core download logic ───────────────────────────────────────────────────
    private static async Task<int> RunAsync(
        string    connectionString,
        string?   queue,
        string?   topic,
        string?   subscription,
        FileInfo  output,
        int       maxMessages)
    {
        // Build a display name for logging
        string displayPath = queue is not null
            ? $"{queue}/$DeadLetterQueue"
            : $"{topic}/subscriptions/{subscription}/$DeadLetterQueue";

        Console.WriteLine($"Connecting to Dead Letter Queue: {displayPath}");

        await using var client   = new ServiceBusClient(connectionString);

        // Use the SDK's native SubQueue.DeadLetter support — no need to build the path manually
        await using var receiver = queue is not null
            ? client.CreateReceiver(
                queue,
                new ServiceBusReceiverOptions
                {
                    ReceiveMode = ServiceBusReceiveMode.PeekLock,
                    SubQueue    = SubQueue.DeadLetter
                })
            : client.CreateReceiver(
                topic!,
                subscription!,
                new ServiceBusReceiverOptions
                {
                    ReceiveMode = ServiceBusReceiveMode.PeekLock,
                    SubQueue    = SubQueue.DeadLetter
                });

        var allMessages = new List<DlqMessageRecord>();
        int batch       = 100;    // max per Peek call
        long? fromSeqNo = null;   // null = start from beginning

        Console.WriteLine("Peeking messages (read-only, nothing will be deleted)...");

        while (true)
        {
            int limit = (maxMessages > 0)
                ? Math.Min(batch, maxMessages - allMessages.Count)
                : batch;

            IReadOnlyList<ServiceBusReceivedMessage> messages = fromSeqNo.HasValue
                ? await receiver.PeekMessagesAsync(limit, fromSeqNo.Value)
                : await receiver.PeekMessagesAsync(limit);

            if (messages.Count == 0)
                break;

            foreach (var msg in messages)
            {
                allMessages.Add(DlqMessageRecord.From(msg));
                Console.Write($"\r  Downloaded {allMessages.Count} message(s)...");
            }

            fromSeqNo = messages[^1].SequenceNumber + 1;

            if (maxMessages > 0 && allMessages.Count >= maxMessages)
                break;
        }

        Console.WriteLine($"\nTotal messages downloaded: {allMessages.Count}");

        if (allMessages.Count == 0)
        {
            Console.WriteLine("Dead Letter Queue is empty. No file written.");
            return 0;
        }

        // Write JSON
        output.Directory?.Create();
        await using var fs = output.Open(FileMode.Create, FileAccess.Write, FileShare.None);
        await JsonSerializer.SerializeAsync(fs, allMessages, JsonOptions);
        await fs.FlushAsync();

        Console.WriteLine($"Saved to: {output.FullName}");
        return 0;
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented        = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };
}

// ── Data model ────────────────────────────────────────────────────────────────
internal sealed record DlqMessageRecord
{
    public long             SequenceNumber         { get; init; }
    public string?          MessageId              { get; init; }
    public string?          Subject                { get; init; }
    public string?          ContentType            { get; init; }
    public string?          CorrelationId          { get; init; }
    public string?          SessionId              { get; init; }
    public string?          ReplyToSessionId       { get; init; }
    public string?          ReplyTo                { get; init; }
    public string?          To                     { get; init; }
    public string?          PartitionKey           { get; init; }
    public string?          DeadLetterReason       { get; init; }
    public string?          DeadLetterErrorDescription { get; init; }
    public string?          DeadLetterSource       { get; init; }
    public DateTimeOffset   EnqueuedTime           { get; init; }
    public DateTimeOffset   ExpiresAt              { get; init; }
    public int              DeliveryCount          { get; init; }
    public TimeSpan         TimeToLive             { get; init; }
    public IDictionary<string, object> ApplicationProperties { get; init; } = new Dictionary<string, object>();

    /// <summary>
    /// Raw message body.
    /// Attempts UTF-8 text first; falls back to Base64 for binary payloads.
    /// </summary>
    public object? Body { get; init; }

    public static DlqMessageRecord From(ServiceBusReceivedMessage msg)
    {
        // Try to parse body as JSON; otherwise keep as plain string / base64
        object? body = TryParseBody(msg);

        // Collect application (custom) properties, converting BinaryData values
        var props = msg.ApplicationProperties
            .ToDictionary(
                kvp => kvp.Key,
                kvp => kvp.Value is BinaryData bd
                    ? (object)Convert.ToBase64String(bd.ToArray())
                    : kvp.Value);

        return new DlqMessageRecord
        {
            SequenceNumber             = msg.SequenceNumber,
            MessageId                  = msg.MessageId,
            Subject                    = msg.Subject,
            ContentType                = msg.ContentType,
            CorrelationId              = msg.CorrelationId,
            SessionId                  = msg.SessionId,
            ReplyToSessionId           = msg.ReplyToSessionId,
            ReplyTo                    = msg.ReplyTo,
            To                         = msg.To,
            PartitionKey               = msg.PartitionKey,
            DeadLetterReason           = msg.DeadLetterReason,
            DeadLetterErrorDescription = msg.DeadLetterErrorDescription,
            DeadLetterSource           = msg.DeadLetterSource,
            EnqueuedTime               = msg.EnqueuedTime,
            ExpiresAt                  = msg.ExpiresAt,
            DeliveryCount              = msg.DeliveryCount,
            TimeToLive                 = msg.TimeToLive,
            ApplicationProperties      = props,
            Body                       = body
        };
    }

    private static object? TryParseBody(ServiceBusReceivedMessage msg)
    {
        try
        {
            var bytes = msg.Body.ToArray();
            if (bytes.Length == 0) return null;

            var text = System.Text.Encoding.UTF8.GetString(bytes);

            // Try JSON object/array
            if ((text.TrimStart().StartsWith('{') || text.TrimStart().StartsWith('[')))
            {
                using var doc = JsonDocument.Parse(text);
                return doc.RootElement.Clone();
            }

            return text;
        }
        catch
        {
            // Binary body → Base64
            return Convert.ToBase64String(msg.Body.ToArray());
        }
    }
}
