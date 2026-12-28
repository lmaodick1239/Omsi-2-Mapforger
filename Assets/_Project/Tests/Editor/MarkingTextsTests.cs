using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using OmsiMapEditor.Core.Localization;
using OmsiMapEditor.OMSI;
using OmsiMapEditor.UI;

namespace OmsiMapEditor.Tests
{
    /// <summary>The marking texts are looked up by enum value, so every style and fill needs its name, short name and description in every language.</summary>
    public sealed class MarkingTextsTests
    {
        private TranslationManager previous;

        [SetUp]
        public void RememberLanguage()
        {
            previous = Loc.Manager;
        }

        [TearDown]
        public void RestoreLanguage()
        {
            Loc.Manager = previous;
        }

        private static void AssertText(string text, string what)
        {
            Assert.That(text, Is.Not.Null.And.Not.Empty, what);
            Assert.That(text, Does.Not.StartWith("["), what + " is a missing key: " + text);
        }

        [Test]
        public void EveryStyleAndFillHasItsTextsInEveryLanguage()
        {
            foreach (var code in new[] { "en-US", "de-DE", "cs-CZ", "es-ES", "fr-FR", "it-IT", "pl-PL", "pt-PT" })
            {
                // A key missing in a language falls back to the English text without failing, so the fallback warning is what shows it.
                var missing = new List<string>();
                var manager = new TranslationManager(TooltipTextTests.LocalesFolder());
                manager.Warn = message => { if (message.StartsWith("Missing translation", StringComparison.Ordinal)) missing.Add(message); };
                Assert.That(manager.SetLanguage(code), Is.True, code);
                Loc.Manager = manager;
                foreach (var style in Enum.GetValues(typeof(OmsiMarkingStyle)).Cast<OmsiMarkingStyle>())
                {
                    AssertText(MarkingTexts.StyleName(style), code + " name of " + style);
                    AssertText(MarkingTexts.StyleInlineName(style), code + " inline name of " + style);
                    AssertText(MarkingTexts.StyleDescription(style), code + " description of " + style);
                }
                foreach (var fill in Enum.GetValues(typeof(OmsiMarkingFill)).Cast<OmsiMarkingFill>())
                {
                    AssertText(MarkingTexts.FillName(fill), code + " name of " + fill);
                    AssertText(MarkingTexts.FillInlineName(fill), code + " inline name of " + fill);
                    AssertText(MarkingTexts.FillDescription(fill), code + " description of " + fill);
                    AssertText(Loc.T("markings.plan.area_selected", ("fill", MarkingTexts.FillInlineName(fill)), ("striped", MarkingTexts.FillHasAngle(fill))), code + " area plan of " + fill);
                    AssertText(Loc.T("markings.status.area_selected", ("fill", MarkingTexts.FillInlineName(fill)), ("striped", MarkingTexts.FillHasAngle(fill))), code + " area status of " + fill);
                }
                AssertText(Loc.T("markings.tile.red_area"), code + " red area tile");
                Assert.That(missing, Is.Empty, code + " falls back to English for: " + string.Join("; ", missing));
            }
        }

        [Test]
        public void TheAreaTextsOfSolidFillsDoNotMentionAnAngle()
        {
            var manager = new TranslationManager(TooltipTextTests.LocalesFolder());
            Assert.That(manager.SetLanguage("en-US"), Is.True);
            Loc.Manager = manager;
            var striped = Loc.T("markings.plan.area_selected", ("fill", "hatched area"), ("striped", MarkingTexts.FillHasAngle(OmsiMarkingFill.Hatched)));
            var solid = Loc.T("markings.plan.area_selected", ("fill", "red surface"), ("striped", MarkingTexts.FillHasAngle(OmsiMarkingFill.Red)));
            Assert.That(striped, Does.Contain("angle"));
            Assert.That(solid, Does.Not.Contain("angle"));
            Assert.That(Loc.T("markings.status.area_selected", ("fill", "red surface"), ("striped", MarkingTexts.FillHasAngle(OmsiMarkingFill.Red))), Does.Not.Contain("angle"));
        }

        [Test]
        public void TheNewMarkingsHaveTheirGermanNames()
        {
            var manager = new TranslationManager(TooltipTextTests.LocalesFolder());
            Assert.That(manager.SetLanguage("de-DE"), Is.True);
            Loc.Manager = manager;
            Assert.AreEqual("Haifischzähne", MarkingTexts.StyleName(OmsiMarkingStyle.SharkTeeth));
            Assert.AreEqual("Radfurt", MarkingTexts.StyleName(OmsiMarkingStyle.CycleCrossing));
            Assert.AreEqual("Rote Fläche", MarkingTexts.FillName(OmsiMarkingFill.Red));
        }
    }
}
