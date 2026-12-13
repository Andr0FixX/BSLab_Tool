using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace BSLabTool.UI.Services
{
    /// <summary>One displayable line of a release-notes document.</summary>
    public enum ReleaseNoteKind
    {
        /// <summary>A "### Heading" / "## Heading" / bold-only line.</summary>
        Heading,

        /// <summary>A "- item", "* item" or "• item" bullet.</summary>
        Bullet,

        /// <summary>A "1. item" numbered bullet.</summary>
        Numbered,

        /// <summary>Anything else: a paragraph of prose.</summary>
        Paragraph,

        /// <summary>A blank separator between two blocks.</summary>
        Blank
    }

    /// <summary>A single rendered row of the release notes.</summary>
    public sealed class ReleaseNoteLine
    {
        public ReleaseNoteKind Kind { get; init; }

        /// <summary>Text with the markdown markers removed. Empty for <see cref="ReleaseNoteKind.Blank"/>.</summary>
        public string Text { get; init; } = string.Empty;

        /// <summary>For <see cref="ReleaseNoteKind.Numbered"/>, the original number (0 when absent).</summary>
        public int Number { get; init; }
    }

    /// <summary>
    /// Turns a release body (markdown from GitHub or the plain sentence stored in
    /// <c>version.json</c>) into a flat list of typed rows, so the updater can draw real
    /// bullets and headings instead of one wall of text.
    ///
    /// It is deliberately a pure function over text: no WPF types, so it can be unit
    /// tested against the exact strings GitHub and version.json produce.
    /// </summary>
    public static class ReleaseNotesFormatter
    {
        private static readonly Regex HeadingPattern = new(@"^\s{0,3}#{1,6}\s+(?<text>.+?)\s*#*\s*$", RegexOptions.Compiled);
        private static readonly Regex BulletPattern = new(@"^\s*(?:[-*+•])\s+(?<text>.+?)\s*$", RegexOptions.Compiled);
        private static readonly Regex NumberedPattern = new(@"^\s*(?<num>\d{1,2})[.)]\s+(?<text>.+?)\s*$", RegexOptions.Compiled);
        private static readonly Regex HorizontalRulePattern = new(@"^\s*(?:-{3,}|\*{3,}|_{3,})\s*$", RegexOptions.Compiled);
        private static readonly Regex BoldOnlyPattern = new(@"^\s*\*\*(?<text>[^*]{3,})\*\*\s*:?\s*$", RegexOptions.Compiled);
        private static readonly Regex InlineBold = new(@"\*\*(?<text>[^*]+)\*\*", RegexOptions.Compiled);
        private static readonly Regex InlineCode = new(@"`(?<text>[^`]+)`", RegexOptions.Compiled);

        /// <summary>Upper bound so a runaway body can never build an unbounded visual tree.</summary>
        public const int MaxLines = 220;

        /// <summary>Parses a release body into typed rows. Never returns null.</summary>
        public static List<ReleaseNoteLine> Parse(string? body)
        {
            var lines = new List<ReleaseNoteLine>();
            if (string.IsNullOrWhiteSpace(body))
            {
                return lines;
            }

            string[] rawLines = body.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');

            foreach (string raw in rawLines)
            {
                if (lines.Count >= MaxLines)
                {
                    break;
                }

                if (string.IsNullOrWhiteSpace(raw))
                {
                    // Collapse runs of blank lines into a single separator.
                    if (lines.Count > 0 && lines[^1].Kind != ReleaseNoteKind.Blank)
                    {
                        lines.Add(new ReleaseNoteLine { Kind = ReleaseNoteKind.Blank });
                    }

                    continue;
                }

                if (HorizontalRulePattern.IsMatch(raw))
                {
                    if (lines.Count > 0 && lines[^1].Kind != ReleaseNoteKind.Blank)
                    {
                        lines.Add(new ReleaseNoteLine { Kind = ReleaseNoteKind.Blank });
                    }

                    continue;
                }

                Match heading = HeadingPattern.Match(raw);
                if (heading.Success)
                {
                    lines.Add(new ReleaseNoteLine
                    {
                        Kind = ReleaseNoteKind.Heading,
                        Text = CleanInline(heading.Groups["text"].Value)
                    });
                    continue;
                }

                Match boldOnly = BoldOnlyPattern.Match(raw);
                if (boldOnly.Success)
                {
                    lines.Add(new ReleaseNoteLine
                    {
                        Kind = ReleaseNoteKind.Heading,
                        Text = CleanInline(boldOnly.Groups["text"].Value)
                    });
                    continue;
                }

                Match bullet = BulletPattern.Match(raw);
                if (bullet.Success)
                {
                    lines.Add(new ReleaseNoteLine
                    {
                        Kind = ReleaseNoteKind.Bullet,
                        Text = CleanInline(bullet.Groups["text"].Value)
                    });
                    continue;
                }

                Match numbered = NumberedPattern.Match(raw);
                if (numbered.Success)
                {
                    int.TryParse(numbered.Groups["num"].Value, out int number);
                    lines.Add(new ReleaseNoteLine
                    {
                        Kind = ReleaseNoteKind.Numbered,
                        Number = number,
                        Text = CleanInline(numbered.Groups["text"].Value)
                    });
                    continue;
                }

                lines.Add(new ReleaseNoteLine
                {
                    Kind = ReleaseNoteKind.Paragraph,
                    Text = CleanInline(raw.Trim())
                });
            }

            // Trim leading/trailing separators so the card does not start or end with a gap.
            while (lines.Count > 0 && lines[0].Kind == ReleaseNoteKind.Blank)
            {
                lines.RemoveAt(0);
            }

            while (lines.Count > 0 && lines[^1].Kind == ReleaseNoteKind.Blank)
            {
                lines.RemoveAt(lines.Count - 1);
            }

            return lines;
        }

        /// <summary>
        /// Splits a single prose paragraph into sentences, so the one-line release note in
        /// version.json can still be shown as readable bullets. A paragraph with no
        /// sentence break stays one item.
        /// </summary>
        public static List<string> SplitSentences(string? text)
        {
            var result = new List<string>();
            if (string.IsNullOrWhiteSpace(text))
            {
                return result;
            }

            string working = text.Trim();
            int start = 0;

            for (int i = 0; i < working.Length; i++)
            {
                if (working[i] != '.')
                {
                    continue;
                }

                // A sentence ends at ". " — but not inside a version such as "v2.7.0"
                // or a decimal such as "2.5".
                bool nextIsSpaceOrEnd = i + 1 >= working.Length || char.IsWhiteSpace(working[i + 1]);
                bool prevIsDigit = i > 0 && char.IsDigit(working[i - 1]);
                bool nextIsDigit = i + 1 < working.Length && char.IsDigit(working[i + 1]);

                if (!nextIsSpaceOrEnd || (prevIsDigit && nextIsDigit))
                {
                    continue;
                }

                string sentence = working.Substring(start, i - start + 1).Trim();
                if (sentence.Length > 1)
                {
                    result.Add(sentence);
                }

                start = i + 1;
            }

            if (start < working.Length)
            {
                string tail = working.Substring(start).Trim();
                if (tail.Length > 0)
                {
                    result.Add(tail);
                }
            }

            return result.Count == 0 ? new List<string> { working } : result;
        }

        /// <summary>Removes the inline markdown that would otherwise render as literal stars.</summary>
        private static string CleanInline(string text)
        {
            string cleaned = InlineBold.Replace(text, m => m.Groups["text"].Value);
            cleaned = InlineCode.Replace(cleaned, m => m.Groups["text"].Value);
            return cleaned.Trim();
        }
    }
}
