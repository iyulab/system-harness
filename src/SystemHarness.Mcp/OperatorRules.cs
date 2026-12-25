using System.Collections.Concurrent;
using System.Text.Json;
using SystemHarness.Mcp.Dispatch;

namespace SystemHarness.Mcp;

/// <summary>
/// The commands the operator forbids (<c>--deny</c>) or lets run only after a person approves each call
/// (<c>--require-approval</c>). An entry is a category (<c>shell</c>) or one command (<c>file.delete</c>). Set at start and
/// never changed; the agent has no command that reads around it.
/// </summary>
public sealed class OperatorRules
{
    private const string SafetyCategory = "safety";

    private readonly HashSet<string> _denied;
    private readonly HashSet<string> _approval;

    // A call that waits for an answer, by command and parameters.
    private readonly ConcurrentDictionary<string, string> _requests = new(StringComparer.Ordinal);

    /// <summary>
    /// Creates the rules from the two operator arguments: names separated by commas, or null for none.
    /// </summary>
    public OperatorRules(string? deny = null, string? requireApproval = null)
    {
        _denied = Parse(deny);
        _approval = Parse(requireApproval);
    }

    /// <summary>
    /// Reads <c>--deny</c> and <c>--require-approval</c> from the command line. An option given twice adds up; the
    /// configuration system would keep the last one and leave the first open without a word.
    /// </summary>
    /// <exception cref="ArgumentException">An option has no value, or an empty name (a space after a comma).</exception>
    public static OperatorRules FromArguments(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);
        return new OperatorRules(Read(args, "deny"), Read(args, "require-approval"));
    }

    private static string? Read(IReadOnlyList<string> args, string option)
    {
        var values = new List<string>();
        for (var i = 0; i < args.Count; i++)
        {
            var arg = args[i];
            var name = arg.StartsWith("--", StringComparison.Ordinal) ? arg[2..] : arg.StartsWith('/') ? arg[1..] : null;
            if (name is null)
                continue;

            var equals = name.IndexOf('=');
            if (!name.AsSpan(0, equals < 0 ? name.Length : equals).Equals(option, StringComparison.OrdinalIgnoreCase))
                continue;

            var value = equals >= 0 ? name[(equals + 1)..] : i + 1 < args.Count ? args[++i] : string.Empty;
            if (value.StartsWith("--", StringComparison.Ordinal) || value.Split(',').Any(string.IsNullOrWhiteSpace))
                throw new ArgumentException($"--{option} needs names separated by commas without spaces, for example --{option}=shell,file.delete.");

            values.Add(value);
        }

        return values.Count == 0 ? null : string.Join(',', values);
    }

    /// <summary>The forbidden categories and commands.</summary>
    public IReadOnlyCollection<string> Denied => _denied;

    /// <summary>The categories and commands that need an approval for each call.</summary>
    public IReadOnlyCollection<string> ApprovalRequired => _approval;

    /// <summary>
    /// Throws when an entry names nothing the server has, so that a typing error does not leave a command open; and when it
    /// names the safety commands, which the rules never hold back.
    /// </summary>
    /// <exception cref="ArgumentException">An entry is not a category or a command, or is a safety command.</exception>
    public void Validate(CommandRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);

        foreach (var name in _denied.Concat(_approval))
        {
            var category = registry.Find(name)?.Category ?? (registry.GetByCategory(name).Count > 0 ? name : null)
                ?? throw new ArgumentException($"'{name}' in --deny or --require-approval is not a category or a command.");

            if (category.Equals(SafetyCategory, StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException($"'{name}' cannot be in --deny or --require-approval: the agent must be able to stop.");
        }
    }

    /// <summary>The refusal of a forbidden command, or null.</summary>
    public string? CheckDenied(CommandDescriptor command)
    {
        ArgumentNullException.ThrowIfNull(command);
        return Names(_denied, command)
            ? McpResponse.Error("denied_by_operator", $"'{command.Name}' was not run: the operator forbids it.")
            : null;
    }

    /// <summary>
    /// The refusal of a call that has no approval yet, or null. The first call writes a confirmation request; the same call
    /// made again after the user approved it runs, once.
    /// </summary>
    public string? CheckApproval(CommandDescriptor command, JsonElement? args)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (!Names(_approval, command))
            return null;

        var parameters = args is { } a ? JsonSerializer.Serialize(a) : "{}";
        var key = $"{command.Name} {parameters}";

        while (true)
        {
            if (!_requests.TryGetValue(key, out var id))
            {
                var created = ConfirmationManager.Create(key, "The operator requires approval for this command.");
                if (!_requests.TryAdd(key, created.Id))
                    continue;

                return Waiting(command, created);
            }

            ConfirmationRequest request;
            try
            {
                request = ConfirmationManager.Check(id);
            }
            catch (Exception ex) when (ex is HarnessException or JsonException or IOException or UnauthorizedAccessException)
            {
                // Unreadable is not approved. Forget it, so the next call asks again.
                _requests.TryRemove(new KeyValuePair<string, string>(key, id));
                return McpResponse.Error("approval_required",
                    $"'{command.Name}' was not run: its approval request could not be read ({ex.Message}). Call it again to ask again.");
            }

            switch (request.Status)
            {
                case ConfirmationStatus.Approved:
                    // One approval, one run: whoever removes it uses it.
                    if (_requests.TryRemove(new KeyValuePair<string, string>(key, id)))
                        return null;
                    continue;

                case ConfirmationStatus.Denied:
                    return McpResponse.Error("approval_denied", $"'{command.Name}' was not run: the user denied this call.");

                default:
                    return Waiting(command, request);
            }
        }
    }

    private static string Waiting(CommandDescriptor command, ConfirmationRequest request) =>
        McpResponse.Error("approval_required",
            $"'{command.Name}' was not run: the operator requires approval. The user approves it by setting \"status\" to " +
            $"\"approved\" in '{request.FilePath}'. Poll safety.check_confirmation with id '{request.Id}', then make the same call again.");

    private static bool Names(HashSet<string> rules, CommandDescriptor command) =>
        rules.Contains(command.Category) || rules.Contains(command.Name)
        // A replay types and clicks what the caller wrote into it.
        || (command.Name == "record.replay" && rules.Any(r => ReplayedCategories.Contains(r.Split('.')[0], StringComparer.OrdinalIgnoreCase)));

    private static readonly string[] ReplayedCategories = ["keyboard", "mouse"];

    private static HashSet<string> Parse(string? names) =>
        new((names ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
            StringComparer.OrdinalIgnoreCase);
}
