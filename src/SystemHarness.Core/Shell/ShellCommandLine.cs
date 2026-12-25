using System.Text;

namespace SystemHarness;

/// <summary>One word of a command line: its text without quotes, whether it began with a quote, and where it starts.</summary>
internal readonly record struct CommandWord(string Text, bool Quoted, int Start);

/// <summary>One command of a line, and whether the command before it feeds it (<c>|</c>).</summary>
/// <param name="Words">Its words; never empty.</param>
/// <param name="Line">The line it stands in.</param>
/// <param name="End">Where it ends in the line.</param>
/// <param name="Piped">Whether the command before it feeds it.</param>
internal sealed record SimpleCommand(IReadOnlyList<CommandWord> Words, string Line, int End, bool Piped)
{
    /// <summary>The command's text from its word at <paramref name="index"/> on, as written.</summary>
    public string From(int index) => index < Words.Count ? Line[Words[index].Start..End] : string.Empty;
}

/// <summary>Whose quoting and escaping a text follows.</summary>
internal enum ShellSyntax
{
    /// <summary><c>cmd.exe</c>: double quotes; <c>^</c> escapes.</summary>
    Cmd,

    /// <summary>PowerShell: both quotes; a backtick escapes.</summary>
    PowerShell,

    /// <summary><c>sh</c> and its relatives: both quotes; a backslash escapes.</summary>
    Posix,

    /// <summary>A program's argument string: double quotes, <c>\"</c>, and no command separators.</summary>
    Arguments,
}

/// <summary>
/// Splits the text a shell runs into its commands, and each command into words. It reads quoting, escapes and separators;
/// it does not expand variables.
/// </summary>
internal static class ShellCommandLine
{
    // Blocks inside a word deeper than this are read as separators instead, which bounds the recursion.
    private const int MaxBlocks = 16;

    public static List<SimpleCommand> Split(string text, ShellSyntax syntax) => Split(text, syntax, fed: false, blocks: 0);

    private static List<SimpleCommand> Split(string text, ShellSyntax syntax, bool fed, int blocks)
    {
        var commands = new List<SimpleCommand>();
        var words = new List<CommandWord>();
        var word = new StringBuilder();
        var wordStart = -1;
        var wordQuoted = false;
        var piped = fed;
        var groups = 0;
        char? quote = null;

        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            var next = i + 1 < text.Length ? text[i + 1] : '\0';

            if (IsEscape(c, next, quote, syntax))
            {
                i++;
                // An escaped line end continues the line
                if (next == '\r' && i + 1 < text.Length && text[i + 1] == '\n')
                    i++;
                if (next is not ('\r' or '\n'))
                    Append(next, i - 1);
            }
            else if (quote is { } open)
            {
                if (c == open)
                    quote = null;
                else
                    word.Append(c);
            }
            else if (c == '"' || (c == '\'' && syntax is (ShellSyntax.PowerShell or ShellSyntax.Posix)))
            {
                quote = c;
                if (wordStart < 0)
                {
                    wordStart = i;
                    wordQuoted = true;
                }
            }
            else if (IsBlockInWord(c))
            {
                // "Remove-Item (Join-Path a b) -Recurse": the block is one argument, and what it runs is read too.
                var end = BlockEnd(text, i, syntax);
                commands.AddRange(Split(text[(i + 1)..end], syntax, piped, blocks + 1));
                if (wordStart < 0)
                {
                    wordStart = i;
                    wordQuoted = true;
                }

                word.Append(text, i, Math.Min(end + 1, text.Length) - i);
                i = Math.Min(end, text.Length - 1);
            }
            else if (IsSeparator(c, i))
            {
                if (syntax == ShellSyntax.Cmd)
                    groups += c == '(' ? 1 : c == ')' ? -1 : 0;

                var ended = EndCommand(i);
                // "a | b" feeds b, "a || b" does not. A line end after "|" continues the pipeline.
                var pipe = c == '|' && next != '|' && (i == 0 || text[i - 1] != '|');
                piped = pipe || (piped && !ended && c is ('{' or '(' or '\n')) || (fed && c is (';' or '\n'));
            }
            else if (char.IsWhiteSpace(c))
            {
                EndWord();
            }
            else
            {
                Append(c, i);
            }
        }

        EndCommand(text.Length);
        return commands;

        void Append(char c, int at)
        {
            if (wordStart < 0)
                wordStart = at;
            word.Append(c);
        }

        void EndWord()
        {
            if (wordStart >= 0)
                words.Add(new CommandWord(word.ToString(), wordQuoted, wordStart));
            word.Clear();
            wordStart = -1;
            wordQuoted = false;
        }

        bool EndCommand(int end)
        {
            EndWord();
            if (words.Count == 0)
                return false;
            commands.Add(new SimpleCommand([.. words], text, end, piped));
            words.Clear();
            return true;
        }

        bool IsBlockInWord(char c) =>
            c is ('(' or '{')
            && syntax is (ShellSyntax.PowerShell or ShellSyntax.Posix)
            && blocks < MaxBlocks
            && (words.Count > 0 || wordStart >= 0);

        bool IsSeparator(char c, int at) => syntax switch
        {
            ShellSyntax.Arguments => false,
            // In cmd a parenthesis groups commands only where a command or a word can begin; in a file name it is a character.
            ShellSyntax.Cmd when c == '(' => wordStart < 0,
            ShellSyntax.Cmd when c == ')' => groups > 0,
            ShellSyntax.Cmd when c is ('{' or '}' or ';') => false,
            // 2>&1
            _ when c == '&' && at > 0 && text[at - 1] == '>' => false,
            _ => c is ('&' or '|' or ';' or '(' or ')' or '{' or '}' or '\n'),
        };
    }

    // Where the block that opens at "start" closes, or the end of the text.
    private static int BlockEnd(string text, int start, ShellSyntax syntax)
    {
        var depth = 0;
        char? quote = null;
        for (var i = start; i < text.Length; i++)
        {
            var c = text[i];
            if (IsEscape(c, i + 1 < text.Length ? text[i + 1] : '\0', quote, syntax))
                i++;
            else if (quote is not null)
                quote = c == quote ? null : quote;
            else if (c is ('"' or '\''))
                quote = c;
            else if (c is ('(' or '{'))
                depth++;
            else if (c is (')' or '}') && --depth == 0)
                return i;
        }

        return text.Length;
    }

    /// <summary>
    /// The words of a program's argument string joined by spaces: what a shell receives as its command text once the
    /// quotes that carried it there are gone.
    /// </summary>
    public static string Unquote(string arguments) =>
        string.Join(' ', Split(arguments, ShellSyntax.Arguments).SelectMany(c => c.Words).Select(w => w.Text));

    private static bool IsEscape(char c, char next, char? quote, ShellSyntax syntax) => next != '\0' && syntax switch
    {
        ShellSyntax.Cmd => c == '^' && quote is null,
        ShellSyntax.PowerShell => c == '`' && quote != '\'',
        ShellSyntax.Posix => c == '\\' && quote != '\'',
        _ => c == '\\' && next == '"',
    };
}
