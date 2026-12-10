// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Collections;
using System.Collections.Generic;
using System.Text;

#nullable enable

namespace Microsoft.Build.Tasks
{
    /// <summary>
    /// dnvlf: runs Exec commands written for cmd.exe through /bin/sh off Windows.
    /// Build events (PreBuildEvent, PostBuildEvent) and Exec commands of Windows projects are written for
    /// cmd.exe: copy, xcopy, if exist, %VAR%, backslash paths. Off Windows, Exec runs its command with /bin/sh,
    /// where they fail. <see cref="IsCmdScript"/> recognises such a command by syntax that only cmd.exe uses,
    /// and <see cref="ToShell"/> translates it, line by line, into a /bin/sh script that does the same.
    /// Commands without cmd-only syntax are left to /bin/sh unchanged. A cmd construct with no translation
    /// becomes an error line that names it, so the build fails with the reason instead of running something else.
    /// Setting <see cref="TranslationEnvironmentVariable"/> to 0 turns the translation off.
    /// </summary>
    internal static class DnvlfCmdScript
    {
        /// <summary>Environment variable that turns the translation off when set to <see cref="TranslationOffValue"/>.</summary>
        internal const string TranslationEnvironmentVariable = "DNVLF_CMD_TRANSLATION";

        /// <summary>Value of <see cref="TranslationEnvironmentVariable"/> that turns the translation off.</summary>
        private const string TranslationOffValue = "0";

        /// <summary>
        /// Start of the line that reports a cmd construct with no translation, in the canonical error format
        /// Exec turns into a build error.
        /// </summary>
        internal const string UnsupportedErrorPrefix = "dnvlf: error DNVLF0001: cmd syntax with no /bin/sh translation";

        /// <summary>Exit code of a script that stops at a cmd construct with no translation.</summary>
        private const int UnsupportedExitCode = 1;

        /// <summary>The cmd.exe device that discards output.</summary>
        private const string NullDevice = "nul";

        /// <summary>The /bin/sh equivalent of <see cref="NullDevice"/>.</summary>
        private const string ShellNullDevice = "/dev/null";

        /// <summary>Line continuation character of cmd.exe, at the end of a line.</summary>
        private const char ContinuationCharacter = '^';

        /// <summary>Escape character of cmd.exe, outside quotes.</summary>
        private const char EscapeCharacter = '^';

        /// <summary>
        /// Shell function of <see cref="ShellFunctions"/> that gives a part of a path, as the ~ modifiers of a cmd.exe
        /// loop variable do: f the full path, d and p the folder with a trailing /, n the name without extension,
        /// x the extension.
        /// </summary>
        private const string PathPartFunction = "dnvlf_pathpart";

        /// <summary>The ~ modifiers of a loop variable that <see cref="PathPartFunction"/> supports, in either case.</summary>
        private const string PathPartModifiers = "fdpnxFDPNX";

        /// <summary>Character that starts a cmd.exe switch, as in copy /Y.</summary>
        private const char SwitchCharacter = '/';

        /// <summary>Longest cmd.exe switch, as in xcopy /EXCLUDE or /D:12-31-2024; longer words are paths.</summary>
        private const int MaximumSwitchLength = 16;

        /// <summary>Commands that exist in cmd.exe and not in /bin/sh: a command line starting with one is cmd syntax.</summary>
        private static readonly HashSet<string> CmdOnlyCommands = new(StringComparer.OrdinalIgnoreCase)
        {
            "copy", "xcopy", "del", "erase", "md", "rd", "move", "ren", "rem", "call", "setlocal", "endlocal",
            "goto", "cls", "title", "pause", "chdir",
        };

        /// <summary>Words that follow "if" in cmd.exe and never in /bin/sh.</summary>
        private static readonly HashSet<string> CmdIfKeywords = new(StringComparer.OrdinalIgnoreCase)
        {
            "exist", "not", "errorlevel", "defined", "/i", "cmdextversion",
        };

        /// <summary>cmd.exe comparison operators of "if", with their /bin/sh test operators.</summary>
        private static readonly Dictionary<string, string> ComparisonOperators = new(StringComparer.OrdinalIgnoreCase)
        {
            ["=="] = "=", ["equ"] = "=", ["neq"] = "!=", ["lss"] = "-lt", ["leq"] = "-le", ["gtr"] = "-gt", ["geq"] = "-ge",
        };

        /// <summary>
        /// Shell functions the translation calls for commands whose behaviour needs more than one /bin/sh command.
        /// <list type="bullet">
        /// <item>dnvlf_xcopy RECURSIVE INTO TARGET SOURCE...: xcopy. RECURSIVE (/S, /E) copies folders with their
        /// subfolders; INTO (/I, or a target ending in /) makes TARGET a folder. A missing source exits with 4,
        /// as xcopy does.</item>
        /// <item>dnvlf_del PATH...: del. A folder loses the files directly in it, as with del FOLDER.</item>
        /// <item>dnvlf_pathpart MODIFIERS NAME: the part of the path in variable NAME that a ~ modifier of a loop
        /// variable gives.</item>
        /// <item>dnvlf_pushd FOLDER, dnvlf_popd: pushd and popd, which /bin/sh lacks. The directory stack is one
        /// variable with the folders separated by |.</item>
        /// </list>
        /// </summary>
        private const string ShellFunctions =
            """
            dnvlf_xcopy() {
            	dnvlf_recursive=$1 dnvlf_into=$2 dnvlf_target=$3
            	shift 3
            	dnvlf_status=0
            	for dnvlf_source in "$@"; do
            		if [ -d "$dnvlf_source" ]; then
            			mkdir -p "$dnvlf_target" || return 4
            			if [ "$dnvlf_recursive" = 1 ]; then
            				cp -Rf "$dnvlf_source/." "$dnvlf_target/" || dnvlf_status=4
            			else
            				find "$dnvlf_source" -maxdepth 1 -type f -exec cp -f {} "$dnvlf_target/" \; || dnvlf_status=4
            			fi
            		elif [ -e "$dnvlf_source" ]; then
            			if [ "$dnvlf_into" = 1 ] || [ $# -gt 1 ] || [ -d "$dnvlf_target" ]; then
            				mkdir -p "$dnvlf_target" && cp -f "$dnvlf_source" "$dnvlf_target/" || dnvlf_status=4
            			else
            				mkdir -p "$(dirname "$dnvlf_target")" && cp -f "$dnvlf_source" "$dnvlf_target" || dnvlf_status=4
            			fi
            		else
            			echo "File not found - $dnvlf_source" >&2
            			dnvlf_status=4
            		fi
            	done
            	return $dnvlf_status
            }
            dnvlf_del() {
            	for dnvlf_path in "$@"; do
            		if [ -d "$dnvlf_path" ]; then
            			find "$dnvlf_path" -maxdepth 1 -type f -exec rm -f {} +
            		else
            			rm -f "$dnvlf_path"
            		fi
            	done
            }
            dnvlf_pathpart() {
            	eval "dnvlf_full=\${$2}"
            	case $dnvlf_full in /*) ;; *) dnvlf_full=$PWD/$dnvlf_full ;; esac
            	dnvlf_name=${dnvlf_full##*/}
            	case $dnvlf_name in
            		*.*) dnvlf_base=${dnvlf_name%.*} dnvlf_extension=.${dnvlf_name##*.} ;;
            		*) dnvlf_base=$dnvlf_name dnvlf_extension= ;;
            	esac
            	case $1 in *f*) printf '%s' "$dnvlf_full"; return ;; esac
            	dnvlf_part=
            	case $1 in *d*|*p*) dnvlf_part=${dnvlf_full%/*}/ ;; esac
            	case $1 in *n*) dnvlf_part=$dnvlf_part$dnvlf_base ;; esac
            	case $1 in *x*) dnvlf_part=$dnvlf_part$dnvlf_extension ;; esac
            	printf '%s' "$dnvlf_part"
            }
            dnvlf_pushd() {
            	dnvlf_directories="$PWD|$dnvlf_directories"
            	cd "$1"
            }
            dnvlf_popd() {
            	[ -n "$dnvlf_directories" ] || return 1
            	cd "${dnvlf_directories%%|*}"
            	dnvlf_directories=${dnvlf_directories#*|}
            }

            """;

        /// <summary>Kinds of token in a cmd.exe command line.</summary>
        internal enum TokenKind
        {
            /// <summary>A command name or an argument, without its quotes and escape characters.</summary>
            Word,

            /// <summary>A command separator: &amp;, &amp;&amp;, || or |.</summary>
            Separator,

            /// <summary>A redirection: &gt;, &gt;&gt;, &lt;, 2&gt;, 2&gt;&gt; or 2&gt;&amp;1.</summary>
            Redirection,

            /// <summary>The opening parenthesis of a block.</summary>
            OpenBlock,

            /// <summary>The closing parenthesis of a block.</summary>
            CloseBlock,
        }

        /// <summary>
        /// True unless <see cref="TranslationEnvironmentVariable"/> turns the translation off.
        /// </summary>
        internal static bool IsTranslationEnabled()
            => Environment.GetEnvironmentVariable(TranslationEnvironmentVariable) != TranslationOffValue;

        /// <summary>
        /// Whether a command uses syntax that only cmd.exe has, so that /bin/sh cannot run it as written.
        /// </summary>
        /// <param name="command">The Exec command, one or more lines.</param>
        /// <returns>True when at least one line is cmd syntax.</returns>
        internal static bool IsCmdScript(string command)
        {
            foreach (string line in JoinContinuationLines(command))
            {
                string trimmed = line.Trim();
                if (trimmed.Length == 0)
                {
                    continue;
                }

                if (trimmed[0] == '@' || trimmed.StartsWith("::", StringComparison.Ordinal))
                {
                    return true;
                }

                string[] words = trimmed.Split([' ', '\t'], 3, StringSplitOptions.RemoveEmptyEntries);
                string first = words[0];
                string second = words.Length > 1 ? words[1] : string.Empty;
                if (CmdOnlyCommands.Contains(first))
                {
                    return true;
                }

                switch (first.ToLowerInvariant())
                {
                    case "if":
                        if (CmdIfKeywords.Contains(second)
                            || (trimmed.IndexOf("==", StringComparison.Ordinal) >= 0 && second.Length > 0 && second[0] != '[' && second != "test" && second != "!"))
                        {
                            return true;
                        }
                        break;
                    case "set":
                        if (second.Equals("/a", StringComparison.OrdinalIgnoreCase)
                            || second.Equals("/p", StringComparison.OrdinalIgnoreCase)
                            || (second.IndexOf('=') >= 0 && second[0] != '-' && second[0] != '+'))
                        {
                            return true;
                        }
                        break;
                    case "exit":
                        if (second.Equals("/b", StringComparison.OrdinalIgnoreCase))
                        {
                            return true;
                        }
                        break;
                    case "cd":
                        if (second.Equals("/d", StringComparison.OrdinalIgnoreCase))
                        {
                            return true;
                        }
                        break;
                    case "mkdir":
                    case "rmdir":
                        if (trimmed.IndexOf('\\') >= 0
                            || trimmed.IndexOf(" /s", StringComparison.OrdinalIgnoreCase) >= 0
                            || trimmed.IndexOf(" /q", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            return true;
                        }
                        break;
                    case "echo":
                        if (second.Equals("off", StringComparison.OrdinalIgnoreCase) || second.Equals("on", StringComparison.OrdinalIgnoreCase))
                        {
                            return true;
                        }
                        break;
                    case "for":
                        if (second.StartsWith("%", StringComparison.Ordinal) || second.StartsWith("/", StringComparison.Ordinal))
                        {
                            return true;
                        }
                        break;
                    default:
                        if (first.StartsWith("echo.", StringComparison.OrdinalIgnoreCase) || first.StartsWith("echo:", StringComparison.OrdinalIgnoreCase))
                        {
                            return true;
                        }
                        break;
                }
            }

            return false;
        }

        /// <summary>
        /// Translates a cmd.exe command into a /bin/sh script that does the same.
        /// </summary>
        /// <param name="command">The Exec command, one or more lines of cmd syntax.</param>
        /// <returns>The script, without the #! line. Its exit code is that of its last command, as with cmd.exe.</returns>
        internal static string ToShell(string command)
        {
            StringBuilder script = new(ShellFunctions);

            // Each open block, innermost last, with the word that closes it in /bin/sh: fi, done or }.
            List<string> blockClosers = [];
            foreach (string line in JoinContinuationLines(command))
            {
                string trimmed = line.Trim();
                if (trimmed.Length == 0)
                {
                    continue;
                }

                if (trimmed.StartsWith("::", StringComparison.Ordinal))
                {
                    continue;
                }

                if (trimmed.StartsWith(":", StringComparison.Ordinal))
                {
                    script.AppendLine(Unsupported("label", trimmed));
                    continue;
                }

                List<(TokenKind Kind, string Text, bool WasQuoted)> tokens = Tokenize(ExpandVariables(trimmed), blockClosers.Count);
                int start = 0;
                while (start < tokens.Count && tokens[start].Kind == TokenKind.CloseBlock)
                {
                    if (blockClosers.Count == 0)
                    {
                        script.AppendLine(Unsupported("unmatched )", trimmed));
                        start = tokens.Count;
                        break;
                    }

                    bool hasElse = start + 1 < tokens.Count && IsWord(tokens[start + 1], "else");
                    if (hasElse && blockClosers[blockClosers.Count - 1] == "fi")
                    {
                        script.AppendLine("else");
                        start += 2;
                        if (start < tokens.Count && tokens[start].Kind == TokenKind.OpenBlock)
                        {
                            int close = FindBlockEnd(tokens, start, tokens.Count);
                            if (close < 0)
                            {
                                // ") else (" continues the block on the following lines.
                                start++;
                                break;
                            }

                            script.AppendLine(TranslateCommandList(tokens, start + 1, close, blockClosers, trimmed));
                            start = close + 1;
                        }
                        else
                        {
                            script.AppendLine(TranslateCommandList(tokens, start, tokens.Count, blockClosers, trimmed));
                            start = tokens.Count;
                        }

                        script.AppendLine(PopCloser(blockClosers));
                        continue;
                    }

                    script.AppendLine(PopCloser(blockClosers));
                    start++;
                }

                if (start < tokens.Count)
                {
                    string translated = TranslateCommandList(tokens, start, tokens.Count, blockClosers, trimmed);
                    if (translated.Length > 0)
                    {
                        script.AppendLine(translated);
                    }
                }
            }

            for (int index = blockClosers.Count - 1; index >= 0; index--)
            {
                script.AppendLine(blockClosers[index]);
            }

            return script.ToString();
        }

        /// <summary>
        /// Splits a command into lines and joins lines that end in the continuation character with the next one.
        /// </summary>
        private static List<string> JoinContinuationLines(string command)
        {
            List<string> lines = [];
            StringBuilder pending = new();
            foreach (string rawLine in command.Replace("\r\n", "\n").Split('\n'))
            {
                string line = rawLine.TrimEnd();
                if (line.Length > 0 && line[line.Length - 1] == ContinuationCharacter && !line.EndsWith("^^", StringComparison.Ordinal))
                {
                    pending.Append(line, 0, line.Length - 1);
                    continue;
                }

                pending.Append(line);
                lines.Add(pending.ToString());
                pending.Clear();
            }

            if (pending.Length > 0)
            {
                lines.Add(pending.ToString());
            }

            return lines;
        }

        /// <summary>
        /// Replaces cmd.exe variables with /bin/sh ones: %NAME% with ${NAME} (in the case the environment uses),
        /// %%x loop variables with ${x}, %%~nxx and other ~ modifiers with a dnvlf_pathpart call, %ERRORLEVEL% with $?,
        /// %CD% with ${PWD}, and %% with %.
        /// Text between percent signs that is no variable name stays as it is.
        /// </summary>
        /// <param name="line">One line of cmd syntax.</param>
        /// <returns>The line with /bin/sh variable references.</returns>
        internal static string ExpandVariables(string line)
        {
            StringBuilder result = new();
            int index = 0;
            while (index < line.Length)
            {
                char current = line[index];
                if (current != '%')
                {
                    result.Append(current);
                    index++;
                    continue;
                }

                if (index + 2 < line.Length && line[index + 1] == '%' && line[index + 2] == '~')
                {
                    int letters = index + 3;
                    while (letters < line.Length && char.IsLetter(line[letters]))
                    {
                        letters++;
                    }

                    string modifiers = letters > index + 3 ? line.Substring(index + 3, letters - index - 4) : string.Empty;
                    if (letters > index + 3 && modifiers.Trim(PathPartModifiers.ToCharArray()).Length == 0)
                    {
                        char variable = line[letters - 1];
                        result.Append(modifiers.Length == 0
                            ? $"${{{variable}}}"
                            : $"$({PathPartFunction} {modifiers.ToLowerInvariant()} {variable})");
                        index = letters;
                        continue;
                    }
                }

                if (index + 1 < line.Length && line[index + 1] == '%')
                {
                    if (index + 2 < line.Length && char.IsLetter(line[index + 2]))
                    {
                        result.Append("${").Append(line[index + 2]).Append('}');
                        index += 3;
                    }
                    else
                    {
                        result.Append('%');
                        index += 2;
                    }

                    continue;
                }

                int close = line.IndexOf('%', index + 1);
                string name = close > index + 1 ? line.Substring(index + 1, close - index - 1) : string.Empty;
                if (name.Length == 0 || !IsVariableName(name))
                {
                    result.Append(current);
                    index++;
                    continue;
                }

                result.Append(VariableReference(name));
                index = close + 1;
            }

            return result.ToString();
        }

        /// <summary>Whether text between two percent signs names a variable: a letter or _, then no spaces or quotes.</summary>
        private static bool IsVariableName(string name)
        {
            if (!(char.IsLetter(name[0]) || name[0] == '_'))
            {
                return false;
            }

            foreach (char character in name)
            {
                if (char.IsWhiteSpace(character) || character == '"' || character == '%' || character == '~' || character == ':')
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>
        /// The /bin/sh reference to a cmd.exe variable, ${CanonicalName}: see <see cref="CanonicalName"/>.
        /// </summary>
        private static string VariableReference(string name)
        {
            if (name.Equals("errorlevel", StringComparison.OrdinalIgnoreCase))
            {
                return "$?";
            }

            if (name.Equals("cd", StringComparison.OrdinalIgnoreCase))
            {
                return "${PWD}";
            }

            return "${" + CanonicalName(name) + "}";
        }

        /// <summary>
        /// The one /bin/sh spelling of a cmd.exe variable name, whose case cmd.exe ignores: the spelling of the
        /// matching variable of the current environment, or else the name in upper case, so that "set config=x"
        /// and "%CONFIG%" name the same variable. Characters /bin/sh does not allow in a name, as in
        /// ProgramFiles(x86), become _.
        /// </summary>
        /// <param name="name">The name as written in the command.</param>
        /// <returns>The /bin/sh variable name.</returns>
        internal static string CanonicalName(string name)
        {
            string spelling = name.ToUpperInvariant();
            foreach (DictionaryEntry entry in Environment.GetEnvironmentVariables())
            {
                if (entry.Key is string key && key.Equals(name, StringComparison.OrdinalIgnoreCase))
                {
                    spelling = key;
                    break;
                }
            }

            return SanitizeName(spelling);
        }

        /// <summary>
        /// Splits one line of cmd syntax into tokens. Quotes group a word and are removed; ^ outside quotes escapes the
        /// next character. Parentheses are block tokens at the start of a word, and a closing one only inside a block.
        /// </summary>
        /// <param name="line">One line of cmd syntax, variables already expanded.</param>
        /// <param name="openBlocks">Number of blocks open before this line, so that ")" can close one.</param>
        /// <returns>The tokens in order.</returns>
        internal static List<(TokenKind Kind, string Text, bool WasQuoted)> Tokenize(string line, int openBlocks)
        {
            List<(TokenKind Kind, string Text, bool WasQuoted)> tokens = [];
            StringBuilder word = new();
            bool inWord = false;
            bool wasQuoted = false;
            bool inQuotes = false;
            int depth = openBlocks;
            for (int index = 0; index < line.Length; index++)
            {
                char current = line[index];
                if (inQuotes)
                {
                    if (current == '"')
                    {
                        inQuotes = false;
                    }
                    else
                    {
                        word.Append(current);
                    }

                    continue;
                }

                char next = index + 1 < line.Length ? line[index + 1] : '\0';
                switch (current)
                {
                    case '"':
                        inQuotes = true;
                        wasQuoted = true;
                        inWord = true;
                        break;
                    case '$' when next == '(' && line.IndexOf(')', index) > index:
                        // A $(...) from variable expansion is one part of a word, spaces included.
                        int substitutionEnd = line.IndexOf(')', index);
                        word.Append(line, index, substitutionEnd - index + 1);
                        inWord = true;
                        index = substitutionEnd;
                        break;
                    case EscapeCharacter when index + 1 < line.Length:
                        word.Append(next);
                        inWord = true;
                        index++;
                        break;
                    case ' ':
                    case '\t':
                        AddWord(tokens, word, ref inWord, ref wasQuoted);
                        break;
                    case '&':
                        AddWord(tokens, word, ref inWord, ref wasQuoted);
                        tokens.Add((TokenKind.Separator, next == '&' ? "&&" : "&", false));
                        index += next == '&' ? 1 : 0;
                        break;
                    case '|':
                        AddWord(tokens, word, ref inWord, ref wasQuoted);
                        tokens.Add((TokenKind.Separator, next == '|' ? "||" : "|", false));
                        index += next == '|' ? 1 : 0;
                        break;
                    case '<':
                        AddWord(tokens, word, ref inWord, ref wasQuoted);
                        tokens.Add((TokenKind.Redirection, "<", false));
                        break;
                    case '>':
                        string stream = string.Empty;
                        if (inWord && !wasQuoted && (word.ToString() == "1" || word.ToString() == "2"))
                        {
                            stream = word.ToString() == "2" ? "2" : string.Empty;
                            word.Clear();
                            inWord = false;
                        }
                        else
                        {
                            AddWord(tokens, word, ref inWord, ref wasQuoted);
                        }

                        if (next == '>')
                        {
                            tokens.Add((TokenKind.Redirection, stream + ">>", false));
                            index++;
                        }
                        else if (next == '&' && index + 2 < line.Length && char.IsDigit(line[index + 2]))
                        {
                            tokens.Add((TokenKind.Redirection, stream + ">&" + line[index + 2], false));
                            index += 2;
                        }
                        else
                        {
                            tokens.Add((TokenKind.Redirection, stream + ">", false));
                        }

                        break;
                    case '(' when !inWord:
                        tokens.Add((TokenKind.OpenBlock, "(", false));
                        depth++;
                        break;
                    case ')' when depth > 0:
                        AddWord(tokens, word, ref inWord, ref wasQuoted);
                        tokens.Add((TokenKind.CloseBlock, ")", false));
                        depth--;
                        break;
                    default:
                        word.Append(current);
                        inWord = true;
                        break;
                }
            }

            AddWord(tokens, word, ref inWord, ref wasQuoted);
            return tokens;
        }

        /// <summary>Adds the word being read, if any, to the tokens and starts a new one.</summary>
        private static void AddWord(List<(TokenKind Kind, string Text, bool WasQuoted)> tokens, StringBuilder word, ref bool inWord, ref bool wasQuoted)
        {
            if (inWord)
            {
                tokens.Add((TokenKind.Word, word.ToString(), wasQuoted));
            }

            word.Clear();
            inWord = false;
            wasQuoted = false;
        }

        /// <summary>
        /// Translates the commands of tokens [start, end): simple commands joined by separators, blocks, and if and
        /// for statements, which take the rest of the line as their body, as in cmd.exe.
        /// </summary>
        /// <param name="tokens">The tokens of one line.</param>
        /// <param name="start">First token to translate.</param>
        /// <param name="end">Token after the last one to translate.</param>
        /// <param name="blockClosers">The open blocks; a block that continues on the next line is added to it.</param>
        /// <param name="line">The line, for error messages.</param>
        /// <returns>/bin/sh text, possibly several lines.</returns>
        private static string TranslateCommandList(List<(TokenKind Kind, string Text, bool WasQuoted)> tokens, int start, int end, List<string> blockClosers, string line)
        {
            StringBuilder result = new();
            int index = start;
            while (index < end)
            {
                (TokenKind kind, string text, _) = tokens[index];
                switch (kind)
                {
                    case TokenKind.Separator:
                        result.Append(' ').Append(text == "&" ? ";" : text).Append(' ');
                        index++;
                        continue;
                    case TokenKind.Redirection:
                        return result.Append(Unsupported("redirection without a command", line)).ToString();
                    case TokenKind.CloseBlock:
                        if (blockClosers.Count == 0)
                        {
                            return result.Append(Unsupported("unmatched )", line)).ToString();
                        }

                        result.Append('\n').Append(PopCloser(blockClosers)).Append('\n');
                        index++;
                        continue;
                    case TokenKind.OpenBlock:
                        int close = FindBlockEnd(tokens, index, end);
                        if (close < 0)
                        {
                            blockClosers.Add("}");
                            return result.Append("{\n").Append(TranslateCommandList(tokens, index + 1, end, blockClosers, line)).ToString();
                        }

                        result.Append("{\n").Append(TranslateCommandList(tokens, index + 1, close, blockClosers, line)).Append("\n}");
                        index = close + 1;
                        continue;
                }

                string name = text.TrimStart('@').ToLowerInvariant();
                if (name == "if")
                {
                    return result.Append(TranslateIf(tokens, index, end, blockClosers, line)).ToString();
                }

                if (name == "for")
                {
                    return result.Append(TranslateFor(tokens, index, end, blockClosers, line)).ToString();
                }

                int commandEnd = index;
                while (commandEnd < end && (tokens[commandEnd].Kind == TokenKind.Word || tokens[commandEnd].Kind == TokenKind.Redirection))
                {
                    commandEnd++;
                }

                result.Append(TranslateSimpleCommand(tokens, index, commandEnd, line));
                index = commandEnd;
            }

            return result.ToString();
        }

        /// <summary>
        /// Translates "if [/i] [not] CONDITION BODY [else BODY]". The conditions are exist PATH, errorlevel N,
        /// defined NAME, and comparisons with == or EQU, NEQ, LSS, LEQ, GTR, GEQ.
        /// </summary>
        private static string TranslateIf(List<(TokenKind Kind, string Text, bool WasQuoted)> tokens, int start, int end, List<string> blockClosers, string line)
        {
            int index = start + 1;
            bool ignoreCase = index < end && IsWord(tokens[index], "/i");
            index += ignoreCase ? 1 : 0;
            bool negate = index < end && IsWord(tokens[index], "not");
            index += negate ? 1 : 0;
            if (index >= end || tokens[index].Kind != TokenKind.Word)
            {
                return Unsupported("if without a condition", line);
            }

            string test;
            string keyword = tokens[index].Text.ToLowerInvariant();
            if (keyword == "exist" && index + 1 < end)
            {
                test = $"ls -d {ShellWord(ToShellPath(tokens[index + 1].Text), allowGlob: true)} >{ShellNullDevice} 2>&1";
                index += 2;
            }
            else if (keyword == "errorlevel" && index + 1 < end)
            {
                test = $"[ $? -ge {ShellWord(tokens[index + 1].Text, allowGlob: false)} ]";
                index += 2;
            }
            else if (keyword == "defined" && index + 1 < end)
            {
                test = $"[ -n \"${{{CanonicalName(tokens[index + 1].Text)}+x}}\" ]";
                index += 2;
            }
            else
            {
                string left;
                string right;
                string comparison;
                string firstWord = tokens[index].Text;
                int equals = firstWord.IndexOf("==", StringComparison.Ordinal);
                if (equals >= 0)
                {
                    left = firstWord.Substring(0, equals);
                    right = firstWord.Substring(equals + 2);
                    comparison = "=";
                    index++;
                    if (right.Length == 0 && index < end && tokens[index].Kind == TokenKind.Word)
                    {
                        right = tokens[index].Text;
                        index++;
                    }
                }
                else if (index + 2 < end && tokens[index + 1].Kind == TokenKind.Word && ComparisonOperators.TryGetValue(tokens[index + 1].Text, out string? shellOperator))
                {
                    left = firstWord;
                    right = tokens[index + 2].Text;
                    comparison = shellOperator;
                    index += 3;
                }
                else
                {
                    return Unsupported("if condition", line);
                }

                string leftWord = ShellWord(left, allowGlob: false);
                string rightWord = ShellWord(right, allowGlob: false);
                if (ignoreCase)
                {
                    leftWord = $"\"$(printf '%s' {leftWord} | tr '[:upper:]' '[:lower:]')\"";
                    rightWord = $"\"$(printf '%s' {rightWord} | tr '[:upper:]' '[:lower:]')\"";
                }

                test = $"[ {leftWord} {comparison} {rightWord} ]";
            }

            string header = $"if {(negate ? "! " : string.Empty)}{test}; then";
            return TranslateBody(tokens, index, end, blockClosers, line, header, "fi", allowElse: true);
        }

        /// <summary>
        /// Translates "for [/d | /l] %%x in (SET) do BODY". Loop variables were already replaced with ${x}.
        /// With /l, SET is "start,step,end". A pattern that matches no file runs the body zero times, as in cmd.exe.
        /// </summary>
        private static string TranslateFor(List<(TokenKind Kind, string Text, bool WasQuoted)> tokens, int start, int end, List<string> blockClosers, string line)
        {
            int index = start + 1;
            string mode = string.Empty;
            if (index < end && tokens[index].Kind == TokenKind.Word && tokens[index].Text.StartsWith("/", StringComparison.Ordinal))
            {
                mode = tokens[index].Text.ToLowerInvariant();
                index++;
            }

            if (mode != string.Empty && mode != "/d" && mode != "/l")
            {
                return Unsupported("for " + mode, line);
            }

            string variable = index < end ? tokens[index].Text : string.Empty;
            if (!variable.StartsWith("${", StringComparison.Ordinal) || !variable.EndsWith("}", StringComparison.Ordinal)
                || index + 2 >= end || !IsWord(tokens[index + 1], "in") || tokens[index + 2].Kind != TokenKind.OpenBlock)
            {
                return Unsupported("for", line);
            }

            string name = variable.Substring(2, variable.Length - 3);
            int setEnd = FindBlockEnd(tokens, index + 2, end);
            if (setEnd < 0 || setEnd + 1 >= end || !IsWord(tokens[setEnd + 1], "do"))
            {
                return Unsupported("for", line);
            }

            List<string> items = [];
            for (int item = index + 3; item < setEnd; item++)
            {
                items.Add(tokens[item].Text);
            }

            string header;
            if (mode == "/l")
            {
                string[] numbers = string.Join(",", items).Split([','], StringSplitOptions.RemoveEmptyEntries);
                if (numbers.Length != 3)
                {
                    return Unsupported("for /l", line);
                }

                header = $"for {name} in $(seq {ShellWord(numbers[0].Trim(), false)} {ShellWord(numbers[1].Trim(), false)} {ShellWord(numbers[2].Trim(), false)}); do";
            }
            else
            {
                StringBuilder set = new();
                bool hasPattern = false;
                foreach (string item in items)
                {
                    hasPattern |= item.IndexOfAny(['*', '?']) >= 0;
                    set.Append(' ').Append(ShellWord(ToShellPath(item), allowGlob: true));
                }

                string skip = mode == "/d"
                    ? $" [ -d \"${name}\" ] || continue;"
                    : hasPattern ? $" [ -e \"${name}\" ] || continue;" : string.Empty;
                header = $"for {name} in{set}; do{skip}";
            }

            return TranslateBody(tokens, setEnd + 2, end, blockClosers, line, header, "done", allowElse: false);
        }

        /// <summary>
        /// Translates the body of an if or for statement: a block in parentheses, which may continue on the next
        /// lines, or the rest of the line. An if body in parentheses may have an else part.
        /// </summary>
        private static string TranslateBody(List<(TokenKind Kind, string Text, bool WasQuoted)> tokens, int start, int end, List<string> blockClosers, string line, string header, string closer, bool allowElse)
        {
            if (start >= end)
            {
                return Unsupported("statement without a body", line);
            }

            if (tokens[start].Kind != TokenKind.OpenBlock)
            {
                return $"{header}\n{TranslateCommandList(tokens, start, end, blockClosers, line)}\n{closer}";
            }

            int close = FindBlockEnd(tokens, start, end);
            if (close < 0)
            {
                blockClosers.Add(closer);
                string opened = TranslateCommandList(tokens, start + 1, end, blockClosers, line);
                return opened.Length > 0 ? $"{header}\n{opened}" : header;
            }

            StringBuilder result = new($"{header}\n{TranslateCommandList(tokens, start + 1, close, blockClosers, line)}");
            int next = close + 1;
            if (allowElse && next < end && IsWord(tokens[next], "else"))
            {
                int elseStart = next + 1;
                result.Append("\nelse\n");
                if (elseStart < end && tokens[elseStart].Kind == TokenKind.OpenBlock)
                {
                    int elseClose = FindBlockEnd(tokens, elseStart, end);
                    if (elseClose < 0)
                    {
                        blockClosers.Add(closer);
                        return result.Append(TranslateCommandList(tokens, elseStart + 1, end, blockClosers, line)).ToString();
                    }

                    result.Append(TranslateCommandList(tokens, elseStart + 1, elseClose, blockClosers, line));
                    next = elseClose + 1;
                }
                else
                {
                    result.Append(TranslateCommandList(tokens, elseStart, end, blockClosers, line));
                    next = end;
                }
            }

            result.Append('\n').Append(closer);
            if (next < end)
            {
                result.Append(TranslateCommandList(tokens, next, end, blockClosers, line));
            }

            return result.ToString();
        }

        /// <summary>
        /// Translates one command without separators: a cmd.exe built-in command, or a program with its arguments.
        /// </summary>
        private static string TranslateSimpleCommand(List<(TokenKind Kind, string Text, bool WasQuoted)> tokens, int start, int end, string line)
        {
            List<(string Text, bool WasQuoted)> words = [];
            StringBuilder redirections = new();
            for (int index = start; index < end; index++)
            {
                (TokenKind kind, string text, bool wasQuoted) = tokens[index];
                if (kind == TokenKind.Word)
                {
                    words.Add((text, wasQuoted));
                    continue;
                }

                redirections.Append(' ').Append(text);
                if (text.EndsWith("&1", StringComparison.Ordinal) || text.EndsWith("&2", StringComparison.Ordinal))
                {
                    continue;
                }

                if (index + 1 >= end || tokens[index + 1].Kind != TokenKind.Word)
                {
                    return Unsupported("redirection without a target", line);
                }

                index++;
                string target = tokens[index].Text;
                redirections.Append(' ').Append(target.Equals(NullDevice, StringComparison.OrdinalIgnoreCase)
                    ? ShellNullDevice
                    : ShellWord(ToShellPath(target), allowGlob: false));
            }

            if (words.Count == 0)
            {
                return Unsupported("redirection without a command", line);
            }

            string commandWord = words[0].Text.TrimStart('@');
            string name = commandWord.ToLowerInvariant();
            List<string> switches = [];
            List<string> arguments = [];
            for (int index = 1; index < words.Count; index++)
            {
                string text = words[index].Text;
                if (!words[index].WasQuoted && IsSwitch(text))
                {
                    switches.Add(text.ToLowerInvariant());
                }
                else
                {
                    arguments.Add(text);
                }
            }

            string redirected = redirections.ToString();
            if (name.StartsWith("echo", StringComparison.Ordinal) && name.Length > "echo".Length && ".:(/".IndexOf(name["echo".Length]) >= 0)
            {
                StringBuilder echoed = new(commandWord.Substring("echo".Length + 1));
                for (int index = 1; index < words.Count; index++)
                {
                    echoed.Append(echoed.Length > 0 ? " " : string.Empty).Append(words[index].WasQuoted ? $"\"{words[index].Text}\"" : words[index].Text);
                }

                return $"printf '%s\\n' {ShellWord(echoed.ToString(), allowGlob: false)}{redirected}";
            }

            switch (name)
            {
                case "echo":
                {
                    if (words.Count == 2 && !words[1].WasQuoted
                        && (words[1].Text.Equals("off", StringComparison.OrdinalIgnoreCase) || words[1].Text.Equals("on", StringComparison.OrdinalIgnoreCase)))
                    {
                        return ":";
                    }

                    StringBuilder echoed = new();
                    for (int index = 1; index < words.Count; index++)
                    {
                        echoed.Append(index > 1 ? " " : string.Empty).Append(words[index].WasQuoted ? $"\"{words[index].Text}\"" : words[index].Text);
                    }

                    return $"printf '%s\\n' {ShellWord(echoed.ToString(), allowGlob: false)}{redirected}";
                }

                case "rem":
                case "setlocal":
                case "endlocal":
                case "cls":
                case "title":
                case "pause":
                    return ":";
                case "copy":
                    if (arguments.Count == 0 || arguments.Count > 2 || arguments.Exists(argument => argument.IndexOf('+') >= 0))
                    {
                        return Unsupported("copy", line);
                    }

                    return $"cp -f {ShellPath(arguments[0])} {ShellPath(arguments.Count > 1 ? arguments[1] : ".")}{redirected}";
                case "move":
                    if (arguments.Count != 2)
                    {
                        return Unsupported("move", line);
                    }

                    return $"mv -f {ShellPath(arguments[0])} {ShellPath(arguments[1])}{redirected}";
                case "xcopy":
                {
                    if (arguments.Count == 0 || arguments.Count > 2)
                    {
                        return Unsupported("xcopy", line);
                    }

                    bool recursive = switches.Contains("/s") || switches.Contains("/e");
                    string source = ToShellPath(arguments[0]);
                    string target = arguments.Count > 1 ? ToShellPath(arguments[1]) : ".";
                    bool into = switches.Contains("/i") || target.EndsWith("/", StringComparison.Ordinal);
                    foreach (string allFiles in new[] { "/*.*", "/*" })
                    {
                        if (source.EndsWith(allFiles, StringComparison.Ordinal))
                        {
                            source = source.Substring(0, source.Length - allFiles.Length);
                            into = true;
                            break;
                        }
                    }

                    return $"dnvlf_xcopy {(recursive ? 1 : 0)} {(into ? 1 : 0)} {ShellWord(target, allowGlob: false)} {ShellWord(source, allowGlob: true)}{redirected}";
                }

                case "del":
                case "erase":
                {
                    if (arguments.Count == 0)
                    {
                        return Unsupported(name, line);
                    }

                    if (!switches.Contains("/s"))
                    {
                        StringBuilder deletion = new("dnvlf_del");
                        foreach (string argument in arguments)
                        {
                            deletion.Append(' ').Append(ShellPath(argument));
                        }

                        return deletion.Append(redirected).ToString();
                    }

                    StringBuilder recursiveDeletion = new();
                    foreach (string argument in arguments)
                    {
                        string path = ToShellPath(argument);
                        int slash = path.LastIndexOf('/');
                        string folder = slash > 0 ? path.Substring(0, slash) : slash == 0 ? "/" : ".";
                        string pattern = path.Substring(slash + 1);
                        recursiveDeletion.Append(recursiveDeletion.Length > 0 ? " && " : string.Empty)
                            .Append($"find {ShellWord(folder, allowGlob: false)} -type f -name {ShellWord(pattern, allowGlob: false)} -exec rm -f {{}} +");
                    }

                    return recursiveDeletion.Append(redirected).ToString();
                }

                case "md":
                case "mkdir":
                {
                    StringBuilder creation = new("mkdir -p");
                    foreach (string argument in arguments)
                    {
                        creation.Append(' ').Append(ShellWord(ToShellPath(argument), allowGlob: false));
                    }

                    return creation.Append(redirected).ToString();
                }

                case "rd":
                case "rmdir":
                {
                    StringBuilder removal = new(switches.Contains("/s") ? "rm -rf" : "rmdir");
                    foreach (string argument in arguments)
                    {
                        removal.Append(' ').Append(ShellPath(argument));
                    }

                    return removal.Append(redirected).ToString();
                }

                case "ren":
                case "rename":
                {
                    if (arguments.Count != 2 || arguments[1].IndexOfAny(['\\', '/', '*', '?']) >= 0 || arguments[0].IndexOfAny(['*', '?']) >= 0)
                    {
                        return Unsupported("ren", line);
                    }

                    string source = ShellWord(ToShellPath(arguments[0]), allowGlob: false);
                    return $"mv -f {source} \"$(dirname {source})\"/{ShellWord(arguments[1], allowGlob: false)}{redirected}";
                }

                case "type":
                {
                    StringBuilder listing = new("cat");
                    foreach (string argument in arguments)
                    {
                        listing.Append(' ').Append(ShellPath(argument));
                    }

                    return listing.Append(redirected).ToString();
                }

                case "set":
                    return TranslateSet(words, line);
                case "cd":
                case "chdir":
                    return arguments.Count == 0
                        ? "pwd" + redirected
                        : $"cd {ShellWord(ToShellPath(string.Join(" ", arguments)), allowGlob: false)}";
                case "pushd":
                    return arguments.Count == 1 ? $"dnvlf_pushd {ShellWord(ToShellPath(arguments[0]), allowGlob: false)}" : Unsupported("pushd", line);
                case "popd":
                    return "dnvlf_popd";
                case "exit":
                    return arguments.Count == 0 ? "exit" : $"exit {ShellWord(arguments[0], allowGlob: false)}";
                case "goto":
                    return arguments.Count == 1 && (arguments[0].Equals(":eof", StringComparison.OrdinalIgnoreCase) || arguments[0].Equals("eof", StringComparison.OrdinalIgnoreCase))
                        ? "exit"
                        : Unsupported("goto", line);
                case "call":
                    if (words.Count < 2 || words[1].Text.StartsWith(":", StringComparison.Ordinal)
                        || words[1].Text.EndsWith(".bat", StringComparison.OrdinalIgnoreCase)
                        || words[1].Text.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase))
                    {
                        return Unsupported("call", line);
                    }

                    return TranslateSimpleCommand(tokens, start + 1, end, line);
                case "where":
                    return $"command -v {string.Join(" ", arguments.ConvertAll(argument => ShellWord(argument, allowGlob: false)))}{redirected}";
            }

            StringBuilder program = new(ShellWord(ToShellPath(commandWord), allowGlob: false));
            for (int index = 1; index < words.Count; index++)
            {
                program.Append(' ').Append(ShellWord(ToShellPath(words[index].Text), allowGlob: false));
            }

            return program.Append(redirected).ToString();
        }

        /// <summary>
        /// Translates "set NAME=value", "set "NAME=value"", "set NAME=" (removes NAME) and "set /a NAME=expression".
        /// The variable is exported, as cmd.exe variables reach the programs it starts.
        /// </summary>
        private static string TranslateSet(List<(string Text, bool WasQuoted)> words, string line)
        {
            if (words.Count < 2)
            {
                return Unsupported("set", line);
            }

            bool arithmetic = words[1].Text.Equals("/a", StringComparison.OrdinalIgnoreCase);
            if (words[1].Text.Equals("/p", StringComparison.OrdinalIgnoreCase))
            {
                return Unsupported("set /p", line);
            }

            StringBuilder assignment = new();
            for (int index = arithmetic ? 2 : 1; index < words.Count; index++)
            {
                assignment.Append(assignment.Length > 0 ? " " : string.Empty).Append(words[index].Text);
            }

            string text = assignment.ToString();
            int equals = text.IndexOf('=');
            if (equals <= 0)
            {
                return Unsupported("set", line);
            }

            string name = CanonicalName(text.Substring(0, equals).Trim());
            string value = text.Substring(equals + 1);
            if (arithmetic)
            {
                return $"{name}=$(( {value} )); export {name}";
            }

            return value.Length == 0 ? $"unset {name}" : $"{name}={ShellWord(value, allowGlob: false)}; export {name}";
        }

        /// <summary>Whether an unquoted word is a cmd.exe switch, as /Y or /D:12-31-2024, rather than an absolute path.</summary>
        private static bool IsSwitch(string word)
            => word.Length > 1 && word.Length <= MaximumSwitchLength && word[0] == SwitchCharacter && word.IndexOf('/', 1) < 0;

        /// <summary>A cmd.exe path as a /bin/sh path: backslashes become slashes.</summary>
        private static string ToShellPath(string path) => path.Replace('\\', '/');

        /// <summary>A cmd.exe path argument of a built-in command, as a /bin/sh word whose wildcards still match files.</summary>
        private static string ShellPath(string path) => ShellWord(ToShellPath(path), allowGlob: true);

        /// <summary>
        /// Quotes text as one /bin/sh word. ${NAME}, $? and $(dnvlf_pathpart ...) from variable expansion still expand; other $, `, " and
        /// \ are literal. With <paramref name="allowGlob"/>, * and ? stay outside the quotes, so they match files,
        /// as they do in the arguments of cmd.exe file commands.
        /// </summary>
        /// <param name="text">The text of the word.</param>
        /// <param name="allowGlob">Whether * and ? match file names.</param>
        /// <returns>The quoted word.</returns>
        internal static string ShellWord(string text, bool allowGlob)
        {
            StringBuilder word = new("\"");
            for (int index = 0; index < text.Length; index++)
            {
                char current = text[index];
                if (current == '$' && index + 1 < text.Length && text[index + 1] == '{')
                {
                    int close = text.IndexOf('}', index);
                    if (close > index)
                    {
                        word.Append(text, index, close - index + 1);
                        index = close;
                        continue;
                    }
                }

                if (current == '$' && string.CompareOrdinal(text, index, "$(" + PathPartFunction, 0, PathPartFunction.Length + 2) == 0)
                {
                    int close = text.IndexOf(')', index);
                    if (close > index)
                    {
                        word.Append(text, index, close - index + 1);
                        index = close;
                        continue;
                    }
                }

                if (current == '$' && index + 1 < text.Length && text[index + 1] == '?')
                {
                    word.Append("$?");
                    index++;
                    continue;
                }

                if (allowGlob && (current == '*' || current == '?'))
                {
                    word.Append('"').Append(current).Append('"');
                    continue;
                }

                if (current == '$' || current == '`' || current == '"' || current == '\\')
                {
                    word.Append('\\');
                }

                word.Append(current);
            }

            return word.Append('"').ToString();
        }

        /// <summary>A cmd.exe variable name as a /bin/sh name: characters other than letters, digits and _ become _.</summary>
        private static string SanitizeName(string name)
        {
            StringBuilder result = new();
            foreach (char character in name)
            {
                result.Append(char.IsLetterOrDigit(character) || character == '_' ? character : '_');
            }

            return result.ToString();
        }

        /// <summary>Whether a token is the word <paramref name="text"/>, ignoring case.</summary>
        private static bool IsWord((TokenKind Kind, string Text, bool WasQuoted) token, string text)
            => token.Kind == TokenKind.Word && !token.WasQuoted && token.Text.Equals(text, StringComparison.OrdinalIgnoreCase);

        /// <summary>Index of the CloseBlock that matches the OpenBlock at <paramref name="open"/>, or -1 when the block continues past <paramref name="end"/>.</summary>
        private static int FindBlockEnd(List<(TokenKind Kind, string Text, bool WasQuoted)> tokens, int open, int end)
        {
            int depth = 0;
            for (int index = open; index < end; index++)
            {
                if (tokens[index].Kind == TokenKind.OpenBlock)
                {
                    depth++;
                }
                else if (tokens[index].Kind == TokenKind.CloseBlock)
                {
                    depth--;
                    if (depth == 0)
                    {
                        return index;
                    }
                }
            }

            return -1;
        }

        /// <summary>Removes the innermost open block and returns the word that closes it.</summary>
        private static string PopCloser(List<string> blockClosers)
        {
            string closer = blockClosers[blockClosers.Count - 1];
            blockClosers.RemoveAt(blockClosers.Count - 1);
            return closer;
        }

        /// <summary>
        /// A /bin/sh line that reports a cmd construct with no translation as a build error and stops the script.
        /// </summary>
        /// <param name="construct">The construct, as "goto" or "for /f".</param>
        /// <param name="line">The cmd line it is in.</param>
        private static string Unsupported(string construct, string line)
            => $"echo '{UnsupportedErrorPrefix} ({construct.Replace("'", "'\\''")}): {line.Replace("'", "'\\''")}' >&2; exit {UnsupportedExitCode}";
    }
}
