namespace SystemHarness;

/// <summary>
/// The commands <see cref="CommandPolicy.CreateDefault"/> blocks: programs by name, and deletions by name and switches.
/// </summary>
internal static class DestructiveCommands
{
    /// <summary>Blocked whatever their arguments.</summary>
    public static readonly string[] Programs =
    [
        "format", "mkfs", "diskpart", "fdisk",
        "shutdown", "reboot",
        "Format-Volume", "Clear-Disk", "Initialize-Disk", "Remove-Partition",
        "Stop-Computer", "Restart-Computer",
    ];

    // Words that run the command after them, and which of their options take a value.
    private static readonly Dictionary<string, string[]> Runners = new(StringComparer.OrdinalIgnoreCase)
    {
        ["start"] = ["/d", "/node", "/affinity"], ["call"] = [], ["do"] = [], ["else"] = [], ["then"] = [], ["while"] = [],
        ["sudo"] = ["-u", "-g", "-h", "-p", "-C", "-D"], ["doas"] = ["-u", "-C"], ["env"] = ["-u", "-C"],
        ["nohup"] = [], ["time"] = ["-f", "-o"], ["exec"] = ["-a"], ["eval"] = [], ["nice"] = ["-n"], ["timeout"] = ["-s", "-k"],
        ["xargs"] = ["-n", "-I", "-P", "-L", "-d", "-E", "-s", "-a"],
        ["Start-Process"] = ["-Verb", "-WindowStyle", "-WorkingDirectory", "-ArgumentList", "-Args"],
        ["saps"] = ["-Verb", "-WindowStyle", "-WorkingDirectory", "-ArgumentList", "-Args"],
        ["Invoke-Expression"] = [], ["iex"] = [], ["."] = [],
    };

    // Programs with an "rm" of their own that does not delete a directory tree of the disk.
    private static readonly HashSet<string> HaveOwnRemove = new(StringComparer.OrdinalIgnoreCase)
    {
        "git", "hg", "svn", "docker", "podman", "kubectl", "npm", "pnpm", "yarn", "dotnet",
    };

    /// <summary>
    /// The word that names the command run by the one at <paramref name="at"/>, or -1: the word after <c>sudo</c>, after
    /// the condition of <c>if</c>, after an assignment (<c>$x = ...</c>, <c>X=1 ...</c>).
    /// </summary>
    public static int NextCommand(IReadOnlyList<CommandWord> words, int at)
    {
        var word = words[at];
        var next = at + 1;

        if (!word.Quoted && word.Text.StartsWith('$'))
            next = next < words.Count && words[next].Text == "=" ? next + 1 : words.Count;
        else if (!word.Quoted && IsAssignment(word.Text))
            _ = next;
        else if (NameOf(word.Text) is var name && name.Equals("if", StringComparison.OrdinalIgnoreCase))
            next = AfterCondition(words, next);
        else if (name.Equals("forfiles", StringComparison.OrdinalIgnoreCase))
            next = AfterWord(words, next, "/c");
        else if (Runners.TryGetValue(name, out var valueOptions))
            next = AfterOptions(words, next, name, valueOptions);
        else
            return -1;

        return next < words.Count ? next : -1;
    }

    private static int AfterOptions(IReadOnlyList<CommandWord> words, int next, string runner, string[] valueOptions)
    {
        // start "title" program
        if (runner.Equals("start", StringComparison.OrdinalIgnoreCase) && next < words.Count && words[next].Quoted)
            next++;

        for (; next < words.Count; next++)
        {
            var text = words[next].Text;
            if (text.Length == 0)
                continue;
            if (words[next].Quoted || text[0] is not ('-' or '/') || (text[0] == '/' && text.IndexOf('/', 1) > 0))
                break;
            if (valueOptions.Contains(text, StringComparer.OrdinalIgnoreCase))
                next++;
        }

        // timeout 10 rm ...
        return runner.Equals("timeout", StringComparison.OrdinalIgnoreCase) ? next + 1 : next;
    }

    // cmd: if [/i] [not] exist x | defined x | errorlevel n | a==b | a EQU b; elsewhere the command follows "if" itself.
    private static int AfterCondition(IReadOnlyList<CommandWord> words, int next)
    {
        while (next < words.Count && words[next].Text.ToUpperInvariant() is "/I" or "NOT")
            next++;

        if (next >= words.Count)
            return next;

        if (words[next].Text.ToUpperInvariant() is "EXIST" or "DEFINED" or "ERRORLEVEL" or "CMDEXTVERSION")
            return next + 2;

        if (words[next].Text.Contains("==", StringComparison.Ordinal))
            return next + 1;

        return next + 1 < words.Count && words[next + 1].Text.ToUpperInvariant() is "==" or "EQU" or "NEQ" or "LSS" or "LEQ" or "GTR" or "GEQ"
            ? next + 3
            : next;
    }

    private static int AfterWord(IReadOnlyList<CommandWord> words, int next, string text)
    {
        while (next < words.Count && !words[next].Text.Equals(text, StringComparison.OrdinalIgnoreCase))
            next++;
        return next + 1;
    }

    private static bool IsAssignment(string word)
    {
        var equals = word.IndexOf('=');
        return equals > 0 && word.AsSpan(0, equals).IndexOfAnyExcept(NameCharacters) < 0;
    }

    private static readonly System.Buffers.SearchValues<char> NameCharacters =
        System.Buffers.SearchValues.Create("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789_");

    /// <summary>Whether the word is a program with a subcommand of that name (<c>git rm -r</c>, <c>docker rm -f</c>).</summary>
    public static bool HasOwnRemove(string word) => HaveOwnRemove.Contains(NameOf(word));

    /// <summary>Whether what follows the word is a command again (<c>docker run image rm -rf /data</c>).</summary>
    public static bool PassesACommand(string word) => word is "run" or "exec" or "--" or "x";

    /// <summary>
    /// A word as a command name: without <c>@</c>, its directory, its extension, and switches glued to it (<c>rd/s/q</c>).
    /// </summary>
    public static string NameOf(string word)
    {
        var text = word.TrimStart('@');
        return Path.GetFileNameWithoutExtension(text[..^GluedSwitches(text).Length]);
    }

    /// <summary>
    /// The switches written against a cmd command without a space (<c>/s/q</c> of <c>rd/s/q</c>), or nothing.
    /// </summary>
    public static string GluedSwitches(string word)
    {
        var slash = word.IndexOf('/');
        if (slash <= 0)
            return string.Empty;

        var name = word[..slash].TrimStart('@');
        var isCommand = IsCmdDelete(name) || name.Equals("cmd", StringComparison.OrdinalIgnoreCase)
            || Programs.Contains(name, StringComparer.OrdinalIgnoreCase);

        // One letter, and a value after a colon: /t:30. More than that is a path ("format/run.sh").
        return isCommand && word[(slash + 1)..].Split('/').All(s => s.Length == 1 || (s.Length > 1 && s[1] == ':'))
            ? word[slash..]
            : string.Empty;
    }

    /// <summary>
    /// What the command at <paramref name="index"/> destroys, or null when it is not a blocked form.
    /// </summary>
    /// <param name="name">Its name, from <see cref="NameOf"/>.</param>
    /// <param name="words">The words of the whole command.</param>
    /// <param name="index">Where the name stands.</param>
    /// <param name="syntax">Whose switches they are: PowerShell's <c>rm</c> is <c>Remove-Item</c>.</param>
    /// <param name="fedRecursively">Whether a recursive listing feeds it.</param>
    public static string? Describe(string name, IReadOnlyList<CommandWord> words, int index, ShellSyntax syntax, bool fedRecursively)
    {
        var arguments = words.Skip(index + 1).Where(w => !w.Quoted).Select(w => w.Text);

        switch (name.ToUpperInvariant())
        {
            case "DEL" or "ERASE" or "RD" or "RMDIR":
                return fedRecursively || arguments.Prepend(GluedSwitches(words[index].Text)).Any(IsCmdRecurse) || arguments.Any(IsPowerShellRecurse)
                    ? $"Recursive '{name}'"
                    : null;

            case "REMOVE-ITEM" or "RI":
                return fedRecursively || arguments.Any(IsPowerShellRecurse) ? $"Recursive '{name}'" : null;

            case "RM":
                return fedRecursively || arguments.Any(a => IsPosixRemoveSwitch(a, forceCounts: syntax != ShellSyntax.PowerShell))
                    || (syntax == ShellSyntax.PowerShell && arguments.Any(IsPowerShellRecurse)) ? $"Recursive or forced '{name}'" : null;

            case "REG":
                return arguments.FirstOrDefault()?.Equals("delete", StringComparison.OrdinalIgnoreCase) == true
                    ? "'reg delete'"
                    : null;

            case "DD":
                return words.Skip(index + 1).Any(w => w.Text.StartsWith("of=/dev/", StringComparison.OrdinalIgnoreCase))
                    ? "'dd' to a device"
                    : null;

            default:
                return null;
        }
    }

    /// <summary>Whether the command lists a tree, so that a deletion it feeds deletes the tree.</summary>
    public static bool IsRecursiveListing(IReadOnlyList<CommandWord> words) =>
        NameOf(words[0].Text).ToUpperInvariant() is "GET-CHILDITEM" or "GCI" or "DIR" or "LS"
        && words.Skip(1).Any(w => !w.Quoted && IsPowerShellRecurse(w.Text));

    private static bool IsCmdDelete(string name) => name.ToUpperInvariant() is "DEL" or "ERASE" or "RD" or "RMDIR";

    // /s, /s/q, /q/s, and glued to a wildcard: *.tmp/s. A path with forward slashes (c:/logs/s) is not a switch.
    private static bool IsCmdRecurse(string word)
    {
        var switches = word.StartsWith('/') ? word : word.LastIndexOf('*') is >= 0 and var star ? word[star..] : string.Empty;
        var parts = switches.Split('/');
        return parts.Skip(1).Any(p => p.Equals("s", StringComparison.OrdinalIgnoreCase));
    }

    // -Recurse, any abbreviation of it, and -Recurse:$true
    private static bool IsPowerShellRecurse(string word)
    {
        if (word.Length < 2 || word[0] is not ('-' or '\u2013' or '\u2014'))
            return false;

        var name = word[1..].Split(':')[0];
        return name.Length > 0
               && "Recurse".StartsWith(name, StringComparison.OrdinalIgnoreCase)
               && !word.EndsWith(":$false", StringComparison.OrdinalIgnoreCase);
    }

    // -r, -rf, -fr, --recursive; -f alone too, except for PowerShell's rm. "-Verbose" is not a cluster of rm's letters.
    private static bool IsPosixRemoveSwitch(string word, bool forceCounts) =>
        word.StartsWith("--", StringComparison.Ordinal)
            ? word is "--recursive" or "--no-preserve-root" || (forceCounts && word == "--force")
            : word.Length > 1 && word[0] == '-'
              && word.AsSpan(1).IndexOfAnyExcept(RemoveLetters) < 0
              && word.AsSpan(1).IndexOfAny(forceCounts ? "rRfF" : "rR") >= 0;

    private static readonly System.Buffers.SearchValues<char> RemoveLetters = System.Buffers.SearchValues.Create("rRfFivIdx");
}
