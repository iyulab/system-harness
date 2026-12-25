using System.Text.RegularExpressions;

namespace SystemHarness;

/// <summary>
/// Defines which shell commands are allowed or blocked.
/// Commands are checked against blocked patterns before execution.
/// </summary>
public sealed class CommandPolicy
{
    private readonly object _lock = new();
    private readonly List<Regex> _blockedPatterns = [];
    private readonly HashSet<string> _blockedPrograms = new(StringComparer.OrdinalIgnoreCase);
    private bool _blocksDestructiveForms;

    /// <summary>
    /// Creates an empty policy (all commands allowed).
    /// </summary>
    public CommandPolicy() { }

    /// <summary>
    /// Blocks commands matching the given regex pattern.
    /// </summary>
    public CommandPolicy BlockPattern(string pattern) => Block(new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.Compiled));

    private CommandPolicy Block(Regex pattern)
    {
        lock (_lock)
            _blockedPatterns.Add(pattern);
        return this;
    }

    /// <summary>
    /// Blocks a specific program from being executed.
    /// </summary>
    public CommandPolicy BlockProgram(string program)
    {
        lock (_lock)
            _blockedPrograms.Add(program);
        return this;
    }

    /// <summary>
    /// Returns a pre-built policy against common destructive commands: formatting and partitioning (<c>format</c>,
    /// <c>diskpart</c>, <c>mkfs</c>, <c>fdisk</c>, <c>Format-Volume</c>, <c>Clear-Disk</c>, ...), shutdown and restart,
    /// recursive deletion (<c>del /s</c>, <c>rd /s</c>, <c>rm -r</c>, <c>Remove-Item -Recurse</c> and their aliases, with
    /// the switches in any order), registry deletion, and writes to a raw disk.
    /// </summary>
    /// <remarks>
    /// The commands of a line are parsed, so text a command only carries in quotes (a commit message, a search pattern) is
    /// not read as a command. The policy guards against mistakes; it is not a security boundary: a program can delete files
    /// without naming any of these commands.
    /// </remarks>
    public static CommandPolicy CreateDefault()
    {
        var policy = new CommandPolicy { _blocksDestructiveForms = true }
            .Block(new Regex(@":\(\)\{.*\|.*\};:", RegexOptions.NonBacktracking))                               // fork bomb
            .Block(new Regex(@">\s*/dev/sd[a-z]", RegexOptions.IgnoreCase | RegexOptions.NonBacktracking));    // write to raw disk

        foreach (var program in DestructiveCommands.Programs)
            policy.BlockProgram(program);

        return policy;
    }

    /// <summary>
    /// Checks whether the given command and program are allowed by this policy.
    /// </summary>
    /// <returns>Null if allowed; violation message if blocked.</returns>
    internal string? CheckViolation(string program, string? arguments)
    {
        arguments ??= string.Empty;

        lock (_lock)
        {
            // The program is quoted so that a path with spaces stays one word.
            return CheckPatterns($"{program} {arguments}")
                   ?? CheckText($"\"{program}\" {arguments}", ShellSyntax.Arguments, depth: 0);
        }
    }

    /// <summary>
    /// Checks a line that <c>cmd.exe /C</c> runs.
    /// </summary>
    /// <returns>Null if allowed; violation message if blocked.</returns>
    internal string? CheckLine(string line)
    {
        lock (_lock)
            return CheckPatterns(line) ?? CheckPatterns($"cmd.exe /C {line}") ?? CheckCmd(line, depth: 1);
    }

    private string? CheckPatterns(string text)
    {
        foreach (var pattern in _blockedPatterns)
        {
            if (pattern.IsMatch(text))
                return $"Command matches blocked pattern: {pattern}";
        }

        return null;
    }

    // A command inside a command inside a command: deeper than anyone writes by hand.
    private const int MaxDepth = 8;

    private string? CheckText(string text, ShellSyntax syntax, int depth)
    {
        if (depth > MaxDepth)
            return "Command is nested too deeply for the command policy to read.";

        // "dir -Recurse | Remove-Item": the switch sits on the command that feeds the deletion.
        var fedRecursively = false;
        foreach (var command in ShellCommandLine.Split(text, syntax))
        {
            if (!command.Piped)
                fedRecursively = false;

            if (CheckCommand(command, syntax, fedRecursively, depth) is { } violation)
                return violation;

            fedRecursively |= DestructiveCommands.IsRecursiveListing(command.Words);
        }

        return null;
    }

    private string? CheckCommand(SimpleCommand command, ShellSyntax syntax, bool fedRecursively, int depth)
    {
        var words = command.Words;

        // Where a program is named: the first word, and after a word that runs the command following it ("start",
        // "sudo", "if exist x"). Anywhere else a bare name is an argument ("dotnet format").
        for (var at = 0; at >= 0; at = DestructiveCommands.NextCommand(words, at))
        {
            var word = words[at];
            var name = DestructiveCommands.NameOf(word.Text);

            if (_blockedPrograms.Contains(name))
                return $"Program '{name}' is blocked by command policy.";

            if (Describe(name, at, fedRecursively) is { } what)
                return what;

            // Whole command text in quotes: cmd /c "rd /s x", iex "..."
            if (word.Quoted && depth > 0 && word.Text.Any(char.IsWhiteSpace)
                && CheckText(word.Text, syntax, depth + 1) is { } inner)
                return inner;

            if (ShellHosts.Contains(name)
                && CheckHost(name, $"{DestructiveCommands.GluedSwitches(word.Text)} {command.From(at + 1)}".Trim(), depth) is { } nested)
                return nested;
        }

        // A deletion is recognised by its name and switches together, so it is looked for at every bare word: the word
        // before it may run it ("docker run x rm -rf /data") without this list knowing.
        var ownSubcommand = false;
        var passed = false;
        for (var i = 1; i < words.Count; i++)
        {
            ownSubcommand = !DestructiveCommands.PassesACommand(words[i - 1].Text)
                            && (ownSubcommand || (!passed && DestructiveCommands.HasOwnRemove(words[i - 1].Text)));
            passed |= DestructiveCommands.PassesACommand(words[i - 1].Text);

            if (!words[i].Quoted && !ownSubcommand
                && Describe(DestructiveCommands.NameOf(words[i].Text), i, fedRecursively: false) is { } what)
                return what;
        }

        return null;

        string? Describe(string name, int index, bool fedRecursively) =>
            _blocksDestructiveForms && DestructiveCommands.Describe(name, words, index, syntax, fedRecursively) is { } what
                ? $"{what} is blocked by command policy."
                : null;
    }

    // A shell host runs part of its arguments as further commands ("cmd /c dir & shutdown /s"). Only that part: the
    // arguments a host hands to a script ("pwsh -File run.ps1 format", "bash run.sh shutdown") are the script's data.
    private string? CheckHost(string name, string arguments, int depth)
    {
        if (CommandPayload(name, arguments) is not { } payload)
            return null;

        return name.ToUpperInvariant() switch
        {
            "CMD" => CheckCmd(payload, depth + 1),
            // PowerShell joins the words it was given, without the quotes that carried them.
            "PWSH" or "POWERSHELL" => CheckText(ShellCommandLine.Unquote(payload), ShellSyntax.PowerShell, depth + 1),
            _ => CheckText(payload, ShellSyntax.Posix, depth + 1),
        };
    }

    private string? CheckCmd(string payload, int depth)
    {
        if (CheckText(payload, ShellSyntax.Cmd, depth) is { } violation)
            return violation;

        // cmd removes the first quote and the last one around its command: cmd /c ""a b.exe" & rd /s x"
        var trimmed = payload.Trim();
        var last = trimmed.LastIndexOf('"');
        return trimmed.StartsWith('"') && last > 0
            ? CheckText(trimmed[1..last] + trimmed[(last + 1)..], ShellSyntax.Cmd, depth)
            : null;
    }

    /// <summary>
    /// The part of a shell host's arguments the host runs as commands, or null when the program is not a shell host or
    /// runs a script file (whose following arguments are data). Unknown shapes return the whole argument string, so an
    /// argument the parser does not understand is still checked.
    /// </summary>
    internal static string? CommandPayload(string programName, string arguments)
    {
        if (programName.Equals("pwsh", StringComparison.OrdinalIgnoreCase) ||
            programName.Equals("powershell", StringComparison.OrdinalIgnoreCase))
        {
            return PowerShellPayload(arguments, bareArgumentIsFile: programName.Equals("pwsh", StringComparison.OrdinalIgnoreCase));
        }

        if (programName.Equals("bash", StringComparison.OrdinalIgnoreCase) ||
            programName.Equals("sh", StringComparison.OrdinalIgnoreCase))
        {
            return PosixShellPayload(arguments);
        }

        // cmd re-parses everything after /c or /k (& | && ||)
        if (programName.Equals("cmd", StringComparison.OrdinalIgnoreCase))
            return CmdPayload(arguments);

        // wsl and ssh run what follows their options (and ssh's host) as a command line
        if (programName.Equals("wsl", StringComparison.OrdinalIgnoreCase))
            return AfterOptions(arguments, ["-d", "--distribution", "-u", "--user", "--cd", "--shell-type"], operands: 0);

        return programName.Equals("ssh", StringComparison.OrdinalIgnoreCase)
            ? AfterOptions(arguments, ["-b", "-c", "-D", "-E", "-e", "-F", "-I", "-i", "-J", "-L", "-l", "-m", "-O", "-o", "-p", "-Q", "-R", "-S", "-W", "-w"], operands: 1)
            : null;
    }

    private static string CmdPayload(string arguments)
    {
        foreach (var (text, start) in Tokenize(arguments))
        {
            if (text.Length < 2 || text[0] != '/')
                break;

            // Switches may be glued: /d/c
            for (var i = 0; i + 1 < text.Length; i++)
            {
                if (text[i] == '/' && text[i + 1] is ('c' or 'C' or 'k' or 'K'))
                    return arguments[(start + i + 2)..];
            }
        }

        return arguments;
    }

    private static string? AfterOptions(string arguments, string[] valueOptions, int operands)
    {
        var tokens = Tokenize(arguments);
        for (var i = 0; i < tokens.Count; i++)
        {
            var (text, start) = tokens[i];
            if (text.StartsWith('-') || text == "~")
            {
                if (valueOptions.Contains(text, StringComparer.Ordinal))
                    i++;
            }
            else if (operands-- <= 0)
            {
                return arguments[start..];
            }
        }

        return null;
    }

    // pwsh/powershell: -Command (-c) and -EncodedCommand (-e/-ec) carry commands; -File (-f) names a script and what
    // follows is its arguments. A first bare argument is a script for pwsh (its default parameter is -File) and a
    // command for Windows PowerShell (default -Command), unless it names a .ps1 file.
    private static string? PowerShellPayload(string arguments, bool bareArgumentIsFile)
    {
        var tokens = Tokenize(arguments);
        for (var i = 0; i < tokens.Count; i++)
        {
            var (text, start) = tokens[i];
            if (text.Length > 1 && text[0] is '-' or '/')
            {
                var name = text[1..].TrimEnd(':');
                if (IsAbbreviation(name, "File", 1))
                    return null;

                if (IsAbbreviation(name, "EncodedCommand", 1) || name.Equals("ec", StringComparison.OrdinalIgnoreCase))
                    return i + 1 < tokens.Count ? DecodeOrRaw(tokens[i + 1].Text) : string.Empty;

                if (IsAbbreviation(name, "Command", 1) || name.Equals("cwa", StringComparison.OrdinalIgnoreCase)
                    || name.Equals("CommandWithArgs", StringComparison.OrdinalIgnoreCase))
                    return arguments[Math.Min(arguments.Length, start + text.Length)..];

                if (PowerShellValueAliases.Contains(name) || PowerShellValueOptions.Any(option => IsAbbreviation(name, option, 2)))
                    i++; // skip the option's value

                continue;
            }

            var isScript = text.EndsWith(".ps1", StringComparison.OrdinalIgnoreCase);
            return isScript || bareArgumentIsFile ? null : arguments[start..];
        }

        return null;
    }

    // bash/sh: -c carries the command string; otherwise the first non-option argument is a script and the rest its data
    private static string? PosixShellPayload(string arguments)
    {
        var tokens = Tokenize(arguments);
        for (var i = 0; i < tokens.Count; i++)
        {
            var (text, start) = tokens[i];
            if (text.StartsWith('-') || text.StartsWith('+'))
            {
                if (text.Length > 1 && text[0] == '-' && text[1] != '-' && text.Contains('c', StringComparison.Ordinal))
                    return PosixCommandText(arguments[Math.Min(arguments.Length, start + text.Length)..].Trim());

                // -o / +o take an option name ("-o pipefail"), which is not a script
                if (text is "-o" or "+o" or "-O" or "+O")
                    i++;

                continue;
            }

            return null;
        }

        return null;
    }

    // The one argument that carries the command, without the quotes around it; its own quotes stay.
    private static string PosixCommandText(string arguments)
    {
        if (arguments.Length == 0 || arguments[0] is not ('"' or '\''))
            return arguments;

        var syntax = arguments[0] == '"' ? ShellSyntax.Arguments : ShellSyntax.Posix;
        return ShellCommandLine.Split(arguments, syntax) is [var first, ..] ? first.Words[0].Text : string.Empty;
    }

    private static bool IsAbbreviation(string name, string parameter, int minimumLength) =>
        name.Length >= minimumLength && name.Length <= parameter.Length &&
        parameter.StartsWith(name, StringComparison.OrdinalIgnoreCase);

    private static string DecodeOrRaw(string value)
    {
        try
        {
            return System.Text.Encoding.Unicode.GetString(Convert.FromBase64String(value));
        }
        catch (FormatException)
        {
            return value;
        }
    }

    // Splits on whitespace outside double or single quotes; each token keeps its start offset, quotes stripped
    private static List<(string Text, int Start)> Tokenize(string arguments)
    {
        var tokens = new List<(string, int)>();
        var i = 0;
        while (i < arguments.Length)
        {
            while (i < arguments.Length && char.IsWhiteSpace(arguments[i]))
                i++;
            if (i >= arguments.Length)
                break;

            var start = i;
            var text = new System.Text.StringBuilder();
            char? quote = null;
            for (; i < arguments.Length; i++)
            {
                var c = arguments[i];
                if (quote is null && char.IsWhiteSpace(c))
                    break;
                if (c is '"' or '\'' && (quote is null || quote == c))
                {
                    quote = quote is null ? c : null;
                    continue;
                }

                text.Append(c);
            }

            tokens.Add((text.ToString(), start));
        }

        return tokens;
    }

    private static readonly HashSet<string> ShellHosts = new(StringComparer.OrdinalIgnoreCase)
    {
        "cmd", "powershell", "pwsh", "bash", "sh", "wsl", "ssh",
    };

    private static readonly HashSet<string> PowerShellValueAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        "ep", "w", "wd", "wo", "o", "of", "if", "config", "v",
    };

    // Options that take a value (the token after them is not a script or a command)
    private static readonly string[] PowerShellValueOptions =
    [
        "ExecutionPolicy", "WorkingDirectory", "ConfigurationName", "ConfigurationFile", "OutputFormat", "InputFormat",
        "WindowStyle", "Version", "SettingsFile", "CustomPipeName", "PSConsoleFile", "WorkingDir",
    ];
}
