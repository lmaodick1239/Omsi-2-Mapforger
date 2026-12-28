using NUnit.Framework;
using OmsiMapEditor.Core.Localization;
using OmsiMapEditor.OMSI;
using OmsiMapEditor.UI;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace OmsiMapEditor.Tests
{
    /// <summary>
    /// What the markings panel holds for Auto markings at a road piece (ADR 106, markings at road pieces, stage E8): the switches start from
    /// what the piece holds, the edge line choice is always given, the give-way marking is kept for the user.
    /// </summary>
    public sealed class MarkingToolOptionsTests
    {
        private const string GiveWayKey = "Mapforge.MarkingGiveWay";

        private TranslationManager previous;
        private string savedGiveWay;

        [SetUp]
        public void UseEnglish()
        {
            previous = Loc.Manager;
            var manager = new TranslationManager(TooltipTextTests.LocalesFolder());
            Assert.That(manager.SetLanguage("en-US"), Is.True);
            Loc.Manager = manager;
            savedGiveWay = PlayerPrefs.HasKey(GiveWayKey) ? PlayerPrefs.GetString(GiveWayKey) : null;
            PlayerPrefs.DeleteKey(GiveWayKey);
        }

        [TearDown]
        public void RestoreUser()
        {
            Loc.Manager = previous;
            if (savedGiveWay != null)
                PlayerPrefs.SetString(GiveWayKey, savedGiveWay);
            else
                PlayerPrefs.DeleteKey(GiveWayKey);
        }

        [Test]
        public void AutoStartsWithAGiveWayLineAndBothSwitchesOff()
        {
            var options = new MarkingToolOptions().PieceAutoOptions;

            Assert.That(options.GiveWay, Is.EqualTo(OmsiGiveWayMarking.Line));
            Assert.That(options.RedCycleCrossing, Is.False);
            Assert.That(options.CutEdgeLine.HasValue, Is.True);
            Assert.That(options.CutEdgeLine.Value, Is.False);
        }

        [Test]
        public void TheSwitchesTakeWhatThePieceHoldsAndTheEdgeLineChoiceIsNeverOpen()
        {
            var panel = new MarkingToolOptions();

            panel.ShowPieceAuto(true, new OmsiPieceMarkingOptions { RedCycleCrossing = true, CutEdgeLine = true }, true);
            Assert.That(panel.PieceAutoOptions.RedCycleCrossing, Is.True);
            Assert.That(panel.PieceAutoOptions.CutEdgeLine, Is.EqualTo(true));

            panel.ShowPieceAuto(true, new OmsiPieceMarkingOptions { RedCycleCrossing = false, CutEdgeLine = false }, true);
            Assert.That(panel.PieceAutoOptions.RedCycleCrossing, Is.False);
            Assert.That(panel.PieceAutoOptions.CutEdgeLine, Is.EqualTo(false));
        }

        [Test]
        public void AHandEditBuildsWithTheEdgeLineChoiceOnlyOnceTheSwitchWasTouched()
        {
            var panel = new MarkingToolOptions();
            panel.ShowPieceAuto(true, new OmsiPieceMarkingOptions { CutEdgeLine = true }, true);
            Assert.That(panel.CutEdgeLineChosen, Is.Null, "a preset is no choice of the user's");

            panel.SetPieceAutoSwitches(null, false);
            Assert.That(panel.CutEdgeLineChosen, Is.EqualTo(false));

            // Another piece starts untouched again.
            panel.ShowPieceAuto(true, new OmsiPieceMarkingOptions { CutEdgeLine = true }, true);
            Assert.That(panel.CutEdgeLineChosen, Is.Null);
        }

        [Test]
        public void ChangingTheCutSwitchInAPanelCountsAsTheUsersChoice()
        {
            // A runtime panel (no editor window), so the test also runs without a graphics device.
            var settings = ScriptableObject.CreateInstance<PanelSettings>();
            var host = new GameObject("MarkingToolOptionsTestHost");
            try
            {
                var document = host.AddComponent<UIDocument>();
                document.panelSettings = settings;
                var panel = new MarkingToolOptions();
                document.rootVisualElement.Add(panel);
                Assert.That(panel.panel, Is.Not.Null, "the change event needs a panel");
                panel.ShowPieceAuto(true, new OmsiPieceMarkingOptions { CutEdgeLine = true }, true);
                Assert.That(panel.CutEdgeLineChosen, Is.Null);

                panel.CutEdgeLineSwitch.value = false;

                Assert.That(panel.CutEdgeLineChosen, Is.EqualTo(false));
            }
            finally
            {
                Object.DestroyImmediate(host);
                Object.DestroyImmediate(settings);
            }
        }

        [Test]
        public void ARebuildOfTheSamePieceKeepsTheSwitchesWhereTheUserLeftThem()
        {
            var panel = new MarkingToolOptions();
            panel.ShowPieceAuto(true, new OmsiPieceMarkingOptions { CutEdgeLine = true }, true);
            panel.SetPieceAutoSwitches(true, false);

            panel.ShowPieceAuto(true, null, true);

            Assert.That(panel.PieceAutoOptions.RedCycleCrossing, Is.True);
            Assert.That(panel.PieceAutoOptions.CutEdgeLine, Is.EqualTo(false));
            Assert.That(panel.CutEdgeLineChosen, Is.EqualTo(false));
        }

        [Test]
        public void AGiveWayChosenByTheCommandLineIsNotKeptForTheUser()
        {
            PlayerPrefs.SetString(GiveWayKey, OmsiGiveWayMarking.Teeth.ToString());
            var panel = new MarkingToolOptions();

            panel.ChooseGiveWay(OmsiGiveWayMarking.Both);

            Assert.That(panel.PieceAutoOptions.GiveWay, Is.EqualTo(OmsiGiveWayMarking.Both));
            Assert.That(PlayerPrefs.GetString(GiveWayKey), Is.EqualTo(OmsiGiveWayMarking.Teeth.ToString()));
        }

        [TestCase("line", OmsiGiveWayMarking.Line)]
        [TestCase("Teeth", OmsiGiveWayMarking.Teeth)]
        [TestCase(" BOTH ", OmsiGiveWayMarking.Both)]
        public void TheCommandLineNamesAGiveWayMarkingInAnyCase(string word, OmsiGiveWayMarking expected)
        {
            Assert.That(MarkingToolOptions.ParseGiveWay(word), Is.EqualTo(expected));
        }

        [TestCase(null)]
        [TestCase("")]
        [TestCase("7")]
        [TestCase("1")]
        [TestCase("zigzag")]
        public void ANumberOrAWordOfNoMarkingIsNoGiveWayMarking(string word)
        {
            Assert.That(MarkingToolOptions.ParseGiveWay(word), Is.Null);
        }

        [Test]
        public void AProfileWithoutAnEdgeLineKeepsTheEdgeLineSwitchOffAndOutOfReach()
        {
            var panel = new MarkingToolOptions();

            panel.ShowPieceAuto(true, new OmsiPieceMarkingOptions { CutEdgeLine = true }, false);
            Assert.That(panel.PieceAutoOptions.CutEdgeLine, Is.EqualTo(false));
            panel.SetPieceAutoSwitches(null, true);
            Assert.That(panel.PieceAutoOptions.CutEdgeLine, Is.EqualTo(false), "a switch that cannot be used stays off");
        }

        [Test]
        public void TheGiveWayMarkingIsKeptForTheUserAndSurvivesAPresetFromAPiece()
        {
            var first = new MarkingToolOptions();
            first.ChooseGiveWay(OmsiGiveWayMarking.Both, persist: true);
            first.ShowPieceAuto(true, new OmsiPieceMarkingOptions { GiveWay = OmsiGiveWayMarking.Line }, true);
            Assert.That(first.PieceAutoOptions.GiveWay, Is.EqualTo(OmsiGiveWayMarking.Both), "the preset of a piece does not change the user's choice");

            var next = new MarkingToolOptions();
            Assert.That(next.PieceAutoOptions.GiveWay, Is.EqualTo(OmsiGiveWayMarking.Both));
            next.ChooseGiveWay(OmsiGiveWayMarking.Teeth, persist: true);
            Assert.That(new MarkingToolOptions().PieceAutoOptions.GiveWay, Is.EqualTo(OmsiGiveWayMarking.Teeth));
        }

        [Test]
        public void AGarbledSavedChoiceFallsBackToTheGiveWayLine()
        {
            PlayerPrefs.SetString(GiveWayKey, "42");

            Assert.That(new MarkingToolOptions().PieceAutoOptions.GiveWay, Is.EqualTo(OmsiGiveWayMarking.Line));
        }
    }
}
