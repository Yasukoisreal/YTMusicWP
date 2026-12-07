using System;
using System.Collections.Generic;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using YTMusicWP.Services;

namespace YTMusicWP.Tests
{
    [TestClass]
    public class RadioBuilderRulesTests
    {
        [TestMethod]
        public void FormatTasteArtistToken_AppendsZOnlyWhenLengthIsThirteen()
        {
            Assert.AreEqual("RDATa0gjdn4cEz", RadioBuilderRules.FormatTasteArtistToken("tastebuilder_selection=/m/0gjdn4c"));
            Assert.AreEqual("RDATa11nvdtgzw1E", RadioBuilderRules.FormatTasteArtistToken("tastebuilder_selection=/g/11nvdtgzw1"));
            Assert.IsNull(RadioBuilderRules.FormatTasteArtistToken(""));
            Assert.IsNull(RadioBuilderRules.FormatTasteArtistToken(null));
        }

        [TestMethod]
        public void FormatSongAndGenreTokens_ParseExpectedIds()
        {
            Assert.AreEqual("RDATvkZnpzY7A1u4", RadioBuilderRules.FormatSongSeedToken("kZnpzY7A1u4"));
            Assert.IsNull(RadioBuilderRules.FormatSongSeedToken("LOCAL:123"));
            Assert.AreEqual("RDATG11rql717l6E", RadioBuilderRules.ExtractGenreSeedToken("RDATG11rql717l6EvkZnpzY7A1u4"));
            Assert.IsNull(RadioBuilderRules.ExtractGenreSeedToken("RDATmXvkZnpzY7A1u4"));
            Assert.IsNull(RadioBuilderRules.ExtractGenreSeedToken("RDAMVMkZnpzY7A1u4"));
        }

        [TestMethod]
        public void BuildRadioId_HandlesSingleArtistThirteenCharZRule()
        {
            Assert.AreEqual("RDATa0gjdn4cEz", RadioBuilderRules.BuildRadioId(new[] { "RDATa0gjdn4cEz" }, new[] { "RDATz", "RDATz" }));
            Assert.AreEqual("RDATa07c0jE", RadioBuilderRules.BuildRadioId(new[] { "RDATa07c0jEz" }, new string[0]));
        }

        [TestMethod]
        public void BuildRadioId_JoinsMultipleArtistsWithCapitalI()
        {
            Assert.AreEqual(
                "RDATa0gjdn4cI020jvtI11stpl5jvqE",
                RadioBuilderRules.BuildRadioId(new[] { "RDATa0gjdn4cEz", "RDATa020jvtE", "RDATa11stpl5jvqE" }, null));
        }

        [TestMethod]
        public void BuildRadioId_OrdersGenresReversedChipsArtistsSongs()
        {
            Assert.AreEqual(
                "RDATmXa0gjdn4cI11hfhf66_dE",
                RadioBuilderRules.BuildRadioId(new[] { "RDATa0gjdn4cEz", "RDATa11hfhf66_dE" }, new[] { "RDATz", "RDATz", "RDATmX" }));
            Assert.AreEqual(
                "RDATmXdXpYa0gjdn4cE",
                RadioBuilderRules.BuildRadioId(new[] { "RDATa0gjdn4cEz" }, new[] { "RDATpY", "RDATdX", "RDATmX" }));
            Assert.AreEqual(
                "RDATG11rql717l6EmXa07c0jEvkZnpzY7A1u4",
                RadioBuilderRules.BuildRadioId(
                    new[] { "RDATvkZnpzY7A1u4", "RDATa07c0jEz", "RDATG11rql717l6E" },
                    new[] { "RDATz", "RDATz", "RDATmX" }));
            Assert.IsNull(RadioBuilderRules.BuildRadioId(new string[0], new[] { "RDATmX" }));
        }

        [TestMethod]
        public void MergeTasteAndLocalSeeds_FiltersRegionalHeadsAndMapsRelated()
        {
            var reg = new RadioSeed { Title = "RegArtist", Token = "RDATa07c0jEz", Kind = RadioSeedKind.Artist };
            var ownHead = new RadioSeed { Title = "OwnArtist", Token = "RDATa11nvdtgzw1E", Kind = RadioSeedKind.Artist };
            var relUnique = new RadioSeed { Title = "RelatedArtist", Token = "RDATa11ykk4vrxjE", Kind = RadioSeedKind.Artist };
            var song = new RadioSeed { Title = "Song", Token = "RDATvkZnpzY7A1u4", Kind = RadioSeedKind.Song };
            var genre = new RadioSeed { Title = "Genre", Token = "RDATG11rql717l6E", Kind = RadioSeedKind.Genre };

            var page = new RadioBuilderPageData { Seeds = new List<RadioSeed> { reg } };
            var tasteLists = new List<IList<RadioSeed>>
            {
                new List<RadioSeed> { ownHead, relUnique, reg },
                new List<RadioSeed> { reg, ownHead }
            };

            RadioBuilderRules.MergeTasteAndLocalSeeds(page, tasteLists, new[] { song }, new[] { genre }, new Random(42));

            Assert.AreEqual(3, page.Seeds.Count);
            Assert.IsTrue(page.Related.ContainsKey(ownHead.Token));
            Assert.AreEqual(1, page.Related[ownHead.Token].Count);
            Assert.AreEqual(relUnique.Token, page.Related[ownHead.Token][0].Token);
        }

        [TestMethod]
        public void TrimToFullRows_DropsOnlyUnpickedTrailingArtists()
        {
            var pickedSong = new RadioSeed { Title = "S", Token = "RDATv1", Kind = RadioSeedKind.Song };
            var pickedArtist = new RadioSeed { Title = "A1", Token = "RDATa1E", Kind = RadioSeedKind.Artist };
            var unpickedA = new RadioSeed { Title = "A2", Token = "RDATa2E", Kind = RadioSeedKind.Artist };
            var unpickedB = new RadioSeed { Title = "A3", Token = "RDATa3E", Kind = RadioSeedKind.Artist };

            var seeds = new List<RadioSeed> { pickedSong, unpickedA, pickedArtist, unpickedB };
            var picked = new HashSet<string> { "RDATa1E" };

            var trimmed = RadioBuilderRules.TrimToFullRows(seeds, 3, picked);
            Assert.AreEqual(3, trimmed.Count);
            Assert.AreEqual("RDATa1E", trimmed[2].Token);
        }
    }
}
