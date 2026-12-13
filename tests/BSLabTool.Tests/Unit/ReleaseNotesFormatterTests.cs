using System.Collections.Generic;
using System.Linq;
using BSLabTool.UI.Services;
using FluentAssertions;
using Xunit;

namespace BSLabTool.Tests.Unit
{
    /// <summary>
    /// The updater draws release notes as real bullets, so the parser that turns a
    /// release body into rows is load-bearing UI code and is tested directly.
    /// </summary>
    public class ReleaseNotesFormatterTests
    {
        [Fact]
        public void Parse_MarkdownBullets_ProducesOneBulletPerLine()
        {
            const string body =
                "### What's new\n" +
                "- Fixed the auto-updater close button\n" +
                "* Rebuilt the Cloud Loader list\n" +
                "• Added Temp Root device panel\n";

            List<ReleaseNoteLine> lines = ReleaseNotesFormatter.Parse(body);

            lines[0].Kind.Should().Be(ReleaseNoteKind.Heading);
            lines[0].Text.Should().Be("What's new");

            var bullets = lines.Where(l => l.Kind == ReleaseNoteKind.Bullet).ToList();
            bullets.Should().HaveCount(3);
            bullets.Select(b => b.Text).Should().Equal(
                "Fixed the auto-updater close button",
                "Rebuilt the Cloud Loader list",
                "Added Temp Root device panel");
        }

        [Fact]
        public void Parse_NumberedList_KeepsTheOriginalNumber()
        {
            List<ReleaseNoteLine> lines = ReleaseNotesFormatter.Parse("1. Check device\n2) Match loader\n");

            lines.Should().HaveCount(2);
            lines[0].Kind.Should().Be(ReleaseNoteKind.Numbered);
            lines[0].Number.Should().Be(1);
            lines[1].Number.Should().Be(2);
            lines[1].Text.Should().Be("Match loader");
        }

        [Fact]
        public void Parse_ProseLine_BecomesParagraph()
        {
            List<ReleaseNoteLine> lines = ReleaseNotesFormatter.Parse("This release adds a real device panel.");

            lines.Should().ContainSingle();
            lines[0].Kind.Should().Be(ReleaseNoteKind.Paragraph);
        }

        [Fact]
        public void Parse_StripsInlineMarkdown()
        {
            List<ReleaseNoteLine> lines = ReleaseNotesFormatter.Parse("- Use `adb devices` then **verify** the serial");

            lines[0].Text.Should().Be("Use adb devices then verify the serial");
        }

        [Fact]
        public void Parse_CollapsesBlankRuns_AndTrimsEdges()
        {
            List<ReleaseNoteLine> lines = ReleaseNotesFormatter.Parse("\n\n- one\n\n\n\n- two\n\n");

            // A run of blank lines becomes exactly one separator, and the edges are trimmed.
            lines.Should().HaveCount(3);
            lines[0].Kind.Should().Be(ReleaseNoteKind.Bullet);
            lines[1].Kind.Should().Be(ReleaseNoteKind.Blank);
            lines[2].Kind.Should().Be(ReleaseNoteKind.Bullet);
            lines.Count(l => l.Kind == ReleaseNoteKind.Blank).Should().Be(1);
        }

        [Fact]
        public void Parse_EmptyOrNull_ReturnsNoRows()
        {
            ReleaseNotesFormatter.Parse(null).Should().BeEmpty();
            ReleaseNotesFormatter.Parse("   ").Should().BeEmpty();
        }

        [Fact]
        public void Parse_HorizontalRule_BecomesSeparatorNotText()
        {
            List<ReleaseNoteLine> lines = ReleaseNotesFormatter.Parse("- one\n---\n- two");

            lines.Should().NotContain(l => l.Text.Contains("---"));
            lines.Last().Text.Should().Be("two");
        }

        [Fact]
        public void SplitSentences_DoesNotSplitVersionNumbers()
        {
            List<string> sentences = ReleaseNotesFormatter.SplitSentences(
                "BS Lab Tool PRO v2.7.0 adds Temp Root. It also fixes the updater.");

            sentences.Should().HaveCount(2);
            sentences[0].Should().Be("BS Lab Tool PRO v2.7.0 adds Temp Root.");
            sentences[1].Should().Be("It also fixes the updater.");
        }

        [Fact]
        public void SplitSentences_NoTerminator_ReturnsWholeText()
        {
            ReleaseNotesFormatter.SplitSentences("no full stop here")
                .Should().Equal("no full stop here");
        }

        [Fact]
        public void SplitSentences_Decimal_IsNotASentenceBreak()
        {
            ReleaseNotesFormatter.SplitSentences("Kernel 4.14.186 is supported. Nothing else changed.")
                .Should().HaveCount(2);
        }

        [Fact]
        public void Parse_ClampsRunawayBody()
        {
            string body = string.Join("\n", Enumerable.Range(0, ReleaseNotesFormatter.MaxLines + 50)
                .Select(i => $"- item {i}"));

            ReleaseNotesFormatter.Parse(body).Count.Should().Be(ReleaseNotesFormatter.MaxLines);
        }
    }
}
