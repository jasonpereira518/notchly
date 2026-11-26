// SPDX-License-Identifier: GPL-3.0-or-later
// Port of the image profile checks of upstream Tests/MediaFeatureTests.swift (round trip, legacy decode, sanitising) plus the
// portability rules of MediaSupport.portableImageProfiles / restoringProfileLogos, the tolerant JSON reading, and the settings mapping.
using System.Text.Json;
using Notchly.Core.Media;
using Notchly.Core.Settings;
using Xunit;

namespace Notchly.Core.Tests;

public class MediaProfileTests
{
    private static SettingsStore Store()
    {
        var store = SettingsStore.InMemory();
        store.RegisterDefaults(Defaults.Registered);
        return store;
    }

    private static MediaImageOptions ProfileOptions() => new(
        0.8, 1400, MediaImageFormat.Png, false,
        MediaImageResizeMode.Exact(900, 600, MediaImageExactResizeMode.Fit),
        new MediaImageWatermark(MediaImageWatermarkKind.Text, "Sample", opacity: 0.5),
        new MediaImageRenamePattern("{name}-{index}"));

    private static MediaImageOptions WithWatermark(MediaImageWatermark watermark) =>
        new(0.7, 1600, MediaImageFormat.Jpeg, true, watermark: watermark);

    private static List<MediaImageProfile> Parse(string json)
    {
        Assert.True(MediaImageJson.TryParseProfiles(json, out var profiles));
        return profiles;
    }

    // What the macOS app writes for the profile of the upstream test (Swift's JSONEncoder, keys in declaration order).
    private const string MacExport =
        "[{\"id\":\"profile-1\",\"name\":\"PNG web\",\"options\":{\"quality\":0.8,\"maxDimension\":1400,\"format\":\"png\"," +
        "\"stripMetadata\":false,\"resizeMode\":{\"kind\":\"exact\",\"maxDimension\":1600,\"width\":900,\"height\":600,\"exactMode\":\"fit\"}," +
        "\"watermark\":{\"kind\":\"text\",\"text\":\"Sample\",\"logoPath\":\"\",\"position\":\"bottomRight\",\"opacity\":0.5,\"margin\":32,\"scale\":0.18}," +
        "\"renamePattern\":{\"rawValue\":\"{name}-{index}\"},\"background\":\"transparent\",\"preserveModificationDate\":false}}]";

    // MARK: Round trip

    [Fact]
    public void ImageProfilesRoundTripConverterOptions()
    {
        var profile = new MediaImageProfile("profile-1", "PNG web", ProfileOptions());
        var decoded = Parse(MediaImageJson.SerializeProfiles([profile]));
        Assert.Single(decoded);
        Assert.Equal(ProfileOptions(), decoded[0].Options);
        Assert.Equal(profile, decoded[0]);
    }

    [Fact]
    public void ProfilesSerialiseToTheSameJsonTheMacAppWrites() =>
        Assert.Equal(MacExport, MediaImageJson.SerializeProfiles([new MediaImageProfile("profile-1", "PNG web", ProfileOptions())]));

    [Fact]
    public void AProfileExportedByTheMacAppLoads()
    {
        var profile = Assert.Single(Parse(MacExport));
        Assert.Equal("profile-1", profile.Id);
        Assert.Equal("PNG web", profile.Name);
        Assert.Equal(ProfileOptions(), profile.Options);
        Assert.Equal(MediaImageResizeKind.Exact, profile.Options.ResizeMode.Kind);
        Assert.Equal(MediaImageExactResizeMode.Fit, profile.Options.ResizeMode.ExactMode);
        Assert.Equal("{name}-{index}", profile.Options.RenamePattern.RawValue);
    }

    [Fact]
    public void TheSerializerReadsAndWritesTheSameJsonAsTheHelpers()
    {
        var profile = new MediaImageProfile("p", "Name", ProfileOptions());
        var json = JsonSerializer.Serialize(profile);
        Assert.Equal(profile, JsonSerializer.Deserialize<MediaImageProfile>(json));
        Assert.Equal(profile, JsonSerializer.Deserialize<MediaImageProfile>(MediaImageJson.SerializeProfiles([profile])[1..^1]));
        Assert.Equal(ProfileOptions(), JsonSerializer.Deserialize<MediaImageOptions>(JsonSerializer.Serialize(ProfileOptions())));
        Assert.Equal(ProfileOptions().Watermark, JsonSerializer.Deserialize<MediaImageWatermark>(JsonSerializer.Serialize(ProfileOptions().Watermark)));
        var list = JsonSerializer.Deserialize<List<MediaImageProfile>>(MacExport);
        Assert.Equal(ProfileOptions(), Assert.Single(list!).Options);
    }

    [Fact]
    public void TheRenamePatternIsStoredAsAnObjectWithRawValue()
    {
        Assert.Equal("{\"rawValue\":\"{name}\"}", JsonSerializer.Serialize(new MediaImageRenamePattern("{name}")));
        Assert.Equal(new MediaImageRenamePattern("x"), JsonSerializer.Deserialize<MediaImageRenamePattern>("{\"rawValue\":\"x\"}"));
        Assert.Equal(new MediaImageRenamePattern("x"), JsonSerializer.Deserialize<MediaImageRenamePattern>("\"x\""));
        Assert.Equal(MediaImageRenamePattern.Automatic, JsonSerializer.Deserialize<MediaImageRenamePattern>("{}"));
    }

    [Fact]
    public void UnicodeTextSurvivesTheRoundTripUnescaped()
    {
        var options = WithWatermark(new MediaImageWatermark(MediaImageWatermarkKind.Text, "\u00A9 Caf\u00E9 \U0001F642"));
        var json = MediaImageJson.SerializeOptions(options);
        Assert.Contains("© Café ", json); // the emoji itself is written as an escaped pair; the rest stays readable
        Assert.Equal(options, MediaImageJson.ParseOptions(json));
    }

    [Fact]
    public void AnEmptyListSerialisesAsAnEmptyArray()
    {
        Assert.Equal("[]", MediaImageJson.SerializeProfiles([]));
        Assert.Empty(Parse("[]"));
    }

    // MARK: Legacy and tolerant decoding

    [Fact]
    public void ImageResizeProfilesCreatedBeforeExactFitFillDecodeWithStretch()
    {
        var mode = JsonSerializer.Deserialize<MediaImageResizeMode>("{\"kind\":\"exact\",\"maxDimension\":1600,\"width\":320,\"height\":180}");
        Assert.Equal(MediaImageExactResizeMode.Stretch, mode!.ExactMode);
        Assert.Equal(MediaImageResizeKind.Exact, mode.Kind);
        Assert.Equal(320, mode.Width);
        Assert.Equal(180, mode.Height);
    }

    [Fact]
    public void AnEmptyResizeObjectTakesEveryDefault() =>
        Assert.Equal(new MediaImageResizeMode(), JsonSerializer.Deserialize<MediaImageResizeMode>("{}"));

    [Fact]
    public void AnUnknownEnumValueFallsBackToItsDefault()
    {
        var mode = JsonSerializer.Deserialize<MediaImageResizeMode>("{\"kind\":\"wild\",\"exactMode\":\"sideways\"}");
        Assert.Equal(MediaImageResizeKind.MaxDimension, mode!.Kind);
        Assert.Equal(MediaImageExactResizeMode.Stretch, mode.ExactMode);
        var watermark = JsonSerializer.Deserialize<MediaImageWatermark>("{\"kind\":\"sparkle\",\"position\":\"nowhere\"}");
        Assert.Equal(MediaImageWatermarkKind.Off, watermark!.Kind);
        Assert.Equal(MediaImageWatermarkPosition.BottomRight, watermark.Position);
        var options = MediaImageJson.ParseOptions("{\"format\":\"bmp\",\"background\":\"pink\"}");
        Assert.Equal(MediaImageFormat.Jpeg, options.Format);
        Assert.Equal(MediaImageBackground.Transparent, options.Background);
    }

    [Fact]
    public void ValuesOfTheWrongTypeTakeTheirDefaultsInsteadOfThrowing()
    {
        var watermark = JsonSerializer.Deserialize<MediaImageWatermark>(
            "{\"kind\":5,\"text\":false,\"logoPath\":null,\"position\":[],\"opacity\":\"high\",\"margin\":\"wide\",\"scale\":{}}");
        Assert.Equal(new MediaImageWatermark(), watermark);
        var options = MediaImageJson.ParseOptions(
            "{\"quality\":\"best\",\"maxDimension\":1.5,\"format\":3,\"stripMetadata\":\"yes\",\"resizeMode\":7,\"watermark\":\"none\",\"renamePattern\":[],\"preserveModificationDate\":1}");
        Assert.Equal(new MediaImageOptions(0.72, 1600, MediaImageFormat.Jpeg, true), options);
    }

    [Fact]
    public void OutOfRangeNumbersAreClampedLikeTheInitialisers()
    {
        var watermark = JsonSerializer.Deserialize<MediaImageWatermark>("{\"opacity\":50,\"margin\":99999,\"scale\":0.0001}");
        Assert.Equal(1, watermark!.Opacity, 9);
        Assert.Equal(2000, watermark.Margin);
        Assert.Equal(0.05, watermark.Scale, 9);
        var mode = JsonSerializer.Deserialize<MediaImageResizeMode>("{\"maxDimension\":-4,\"width\":9999999,\"height\":0}");
        Assert.Equal(1600, mode!.MaxDimension);
        Assert.Equal(20_000, mode.Width);
        Assert.Equal(1200, mode.Height);
        Assert.Equal(0.1, MediaImageJson.ParseOptions("{\"quality\":-1}").Quality, 9);
        Assert.Equal(1, MediaImageJson.ParseOptions("{\"quality\":1e300}").Quality, 9);
    }

    [Fact]
    public void AWholeNumberWrittenWithAFractionCountsAsAnInteger()
    {
        Assert.Equal(900, JsonSerializer.Deserialize<MediaImageResizeMode>("{\"width\":900.0}")!.Width);
        Assert.Equal(1600, JsonSerializer.Deserialize<MediaImageResizeMode>("{\"width\":900.5}")!.Width);
        Assert.Equal(900, JsonSerializer.Deserialize<MediaImageResizeMode>("{\"width\":9e2}")!.Width);
        Assert.Equal(1600, JsonSerializer.Deserialize<MediaImageResizeMode>("{\"width\":1e40}")!.Width);
    }

    [Fact]
    public void AMissingResizeModeFollowsTheLegacyMaxSide()
    {
        var options = MediaImageJson.ParseOptions("{\"quality\":0.5,\"maxDimension\":12000,\"format\":\"heic\",\"stripMetadata\":false}");
        Assert.Equal(MediaImageResizeMode.ForMaxDimension(12_000), options.ResizeMode);
        Assert.Equal(MediaImageFormat.Heic, options.Format);
        Assert.False(options.StripMetadata);
    }

    [Fact]
    public void AProfileWithMissingFieldsStillLoadsAndIsRepairedBySanitising()
    {
        var profiles = Parse("[{},{\"name\":\"Mine\"},{\"id\":\"x\",\"options\":{}}]");
        Assert.Equal(3, profiles.Count);
        var clean = MediaImageSupport.SanitizedProfiles(profiles);
        Assert.Equal(["Profile 1", "Mine", "Profile 3"], clean.Select(p => p.Name));
        Assert.Equal(3, clean.Select(p => p.Id).Distinct().Count());
        Assert.Contains("x", clean.Select(p => p.Id));
        Assert.All(clean, p => Assert.Equal(new MediaImageOptions(0.72, 1600, MediaImageFormat.Jpeg, true), p.Options));
    }

    [Fact]
    public void EntriesThatAreNotObjectsAreSkipped()
    {
        var profiles = Parse("[1,\"two\",null,[3],{\"id\":\"ok\",\"name\":\"Kept\"},true]");
        Assert.Equal("ok", Assert.Single(profiles).Id);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not json")]
    [InlineData("{\"id\":\"a\"}")]
    [InlineData("\"[]\"")]
    [InlineData("42")]
    [InlineData("null")]
    [InlineData("[{\"id\":")]
    [InlineData("[1,]x")]
    public void TextThatIsNotAJsonArrayIsRefusedNotThrown(string raw)
    {
        Assert.False(MediaImageJson.TryParseProfiles(raw, out var profiles));
        Assert.Empty(profiles);
    }

    [Fact]
    public void ANullStringIsRefused() => Assert.False(MediaImageJson.TryParseProfiles(null, out _));

    [Fact]
    public void ParsingOptionsFromGarbageGivesTheDefaults()
    {
        var defaults = new MediaImageOptions(0.72, 1600, MediaImageFormat.Jpeg, true);
        Assert.Equal(defaults, MediaImageJson.ParseOptions(null));
        Assert.Equal(defaults, MediaImageJson.ParseOptions("nonsense"));
        Assert.Equal(defaults, MediaImageJson.ParseOptions("[]"));
        Assert.Equal(defaults, MediaImageJson.ParseOptions("{}"));
    }

    [Fact]
    public void ExtraPropertiesAreIgnored() =>
        Assert.Equal(ProfileOptions(), Assert.Single(Parse(MacExport.Replace("\"name\":\"PNG web\"", "\"name\":\"PNG web\",\"future\":{\"a\":1}"))).Options);

    // MARK: Sanitising

    [Fact]
    public void ImageProfilesSanitizeEmptyNamesAndDuplicateIds()
    {
        var sanitized = MediaImageSupport.SanitizedProfiles(
        [
            new MediaImageProfile("same", "  ", ProfileOptions()),
            new MediaImageProfile("same", " Work ", ProfileOptions()),
        ]);
        Assert.Equal(2, sanitized.Count);
        Assert.Equal("Profile 1", sanitized[0].Name);
        Assert.Equal("Work", sanitized[1].Name);
        Assert.NotEqual(sanitized[0].Id, sanitized[1].Id);
        Assert.Equal("same", sanitized[0].Id);
    }

    [Fact]
    public void SanitisingKeepsTheOptionsAndTheOrder()
    {
        var options = ProfileOptions();
        var sanitized = MediaImageSupport.SanitizedProfiles(
            [new MediaImageProfile("a", "A", options), new MediaImageProfile("b", "B", options)]);
        Assert.Equal(["a", "b"], sanitized.Select(p => p.Id));
        Assert.All(sanitized, p => Assert.Equal(options, p.Options));
    }

    [Fact]
    public void ABlankIdGetsAFreshOneAndIdsAreTrimmed()
    {
        var ids = new Queue<string>(["gen-1", "gen-2"]);
        var sanitized = MediaImageSupport.SanitizedProfiles(
            [new MediaImageProfile("  ", "A", ProfileOptions()), new MediaImageProfile(" b ", "B", ProfileOptions()), new MediaImageProfile("b", "C", ProfileOptions())],
            ids.Dequeue);
        Assert.Equal(["gen-1", "b", "gen-2"], sanitized.Select(p => p.Id));
    }

    [Fact]
    public void ANewProfileGetsAnUpperCaseGuidId()
    {
        var profile = new MediaImageProfile(null, "New", ProfileOptions());
        Assert.True(Guid.TryParseExact(profile.Id, "D", out _));
        Assert.Equal(profile.Id.ToUpperInvariant(), profile.Id);
    }

    [Fact]
    public void ProfileNamesAreCountedFromOne()
    {
        var sanitized = MediaImageSupport.SanitizedProfiles(Enumerable.Range(0, 3).Select(i => new MediaImageProfile($"id{i}", "", ProfileOptions())));
        Assert.Equal(["Profile 1", "Profile 2", "Profile 3"], sanitized.Select(p => p.Name));
    }

    // MARK: Portability

    private static string Profiles(params MediaImageProfile[] profiles) => MediaImageJson.SerializeProfiles(profiles);

    private static MediaImageProfile LogoProfile(string id, string name = "Logo", MediaImageWatermarkKind kind = MediaImageWatermarkKind.TextAndLogo, string text = "Copyright") =>
        new(id, name, WithWatermark(new MediaImageWatermark(kind, text, @"C:\Logos\mine.png", MediaImageWatermarkPosition.TopLeft, 0.6, 10, 0.3)));

    [Fact]
    public void ExportingProfilesStripsTheLogoPathAndKeepsTheText()
    {
        var portable = Parse(MediaProfilePortability.PortableProfiles(Profiles(LogoProfile("a")))!);
        var watermark = Assert.Single(portable).Options.Watermark;
        Assert.Equal(MediaImageWatermarkKind.Text, watermark.Kind);
        Assert.Equal("", watermark.LogoPath);
        Assert.Equal("Copyright", watermark.Text);
        Assert.Equal(MediaImageWatermarkPosition.TopLeft, watermark.Position);
        Assert.Equal(0.6, watermark.Opacity, 9);
        Assert.Equal(10, watermark.Margin);
        Assert.Equal(0.3, watermark.Scale, 9);
    }

    [Fact]
    public void ALogoOnlyWatermarkBecomesOffWhenExported()
    {
        var portable = Parse(MediaProfilePortability.PortableProfiles(Profiles(LogoProfile("a", kind: MediaImageWatermarkKind.Logo)))!);
        Assert.Equal(MediaImageWatermarkKind.Off, portable[0].Options.Watermark.Kind);
        Assert.Equal("", portable[0].Options.Watermark.LogoPath);
    }

    [Fact]
    public void TextAndLogoWithBlankTextBecomesOffWhenExported()
    {
        var portable = Parse(MediaProfilePortability.PortableProfiles(Profiles(LogoProfile("a", text: "   ")))!);
        Assert.Equal(MediaImageWatermarkKind.Off, portable[0].Options.Watermark.Kind);
    }

    [Fact]
    public void ProfilesWithoutALogoExportUnchanged()
    {
        var raw = Profiles(new MediaImageProfile("a", "Plain", ProfileOptions()));
        Assert.Equal(raw, MediaProfilePortability.PortableProfiles(raw));
    }

    [Fact]
    public void ExportingKeepsEverythingElseOfTheProfile()
    {
        var portable = Parse(MediaProfilePortability.PortableProfiles(Profiles(LogoProfile("a", "Branded")))!);
        Assert.Equal("a", portable[0].Id);
        Assert.Equal("Branded", portable[0].Name);
        Assert.Equal(0.7, portable[0].Options.Quality, 9);
        Assert.Equal(MediaImageFormat.Jpeg, portable[0].Options.Format);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("{}")]
    [InlineData("null")]
    public void ExportingAnUnreadableListGivesNothing(string raw) => Assert.Null(MediaProfilePortability.PortableProfiles(raw));

    [Fact]
    public void ExportingAnEmptyListGivesAnEmptyList() => Assert.Equal("[]", MediaProfilePortability.PortableProfiles("[]"));

    [Fact]
    public void ThePortableTextNeverContainsALocalPath()
    {
        var portable = MediaProfilePortability.PortableProfiles(Profiles(LogoProfile("a"), LogoProfile("b", kind: MediaImageWatermarkKind.Logo)))!;
        Assert.DoesNotContain("Logos", portable);
        Assert.DoesNotContain("mine.png", portable);
    }

    [Fact]
    public void ARenamedAndReorderedProfileGetsItsLogoBackByItsId()
    {
        var local = Profiles(new MediaImageProfile("other", "Other", ProfileOptions()), LogoProfile("a", "Before"));
        var edited = Parse(MediaProfilePortability.PortableProfiles(local)!);
        var portable = Profiles(new MediaImageProfile("new", "New", ProfileOptions()), edited[1] with { Name = "Renamed" }, edited[0]);
        var restored = Parse(MediaProfilePortability.RestoredProfiles(portable, local));
        Assert.Equal(["New", "Renamed", "Other"], restored.Select(p => p.Name));
        var logo = restored[1].Options.Watermark;
        Assert.Equal(MediaImageWatermarkKind.TextAndLogo, logo.Kind);
        Assert.Equal(@"C:\Logos\mine.png", logo.LogoPath);
        Assert.Equal(MediaImageWatermarkKind.Text, restored[0].Options.Watermark.Kind);
        Assert.Equal("", restored[2].Options.Watermark.LogoPath);
    }

    [Fact]
    public void ALogoOnlyProfileIsRestoredFromOff()
    {
        var local = Profiles(LogoProfile("a", kind: MediaImageWatermarkKind.Logo));
        var restored = Parse(MediaProfilePortability.RestoredProfiles(MediaProfilePortability.PortableProfiles(local)!, local));
        Assert.Equal(MediaImageWatermarkKind.Logo, restored[0].Options.Watermark.Kind);
        Assert.Equal(@"C:\Logos\mine.png", restored[0].Options.Watermark.LogoPath);
    }

    [Fact]
    public void AProfileThatIsNotInTheLocalListGetsNoLogo()
    {
        var local = Profiles(LogoProfile("a"));
        var portable = MediaProfilePortability.PortableProfiles(Profiles(LogoProfile("elsewhere")))!;
        Assert.Equal(portable, MediaProfilePortability.RestoredProfiles(portable, local));
    }

    [Fact]
    public void ADuplicateIdInThePortableFileRestoresNothing()
    {
        var local = Profiles(LogoProfile("a"));
        var portable = MediaProfilePortability.PortableProfiles(Profiles(LogoProfile("a"), LogoProfile("a", "Twin")))!;
        Assert.Equal(portable, MediaProfilePortability.RestoredProfiles(portable, local));
    }

    [Fact]
    public void ADuplicateIdInTheLocalListRestoresNothing()
    {
        var local = Profiles(LogoProfile("a"), LogoProfile("a", "Twin"));
        var portable = MediaProfilePortability.PortableProfiles(Profiles(LogoProfile("a")))!;
        Assert.Equal(portable, MediaProfilePortability.RestoredProfiles(portable, local));
    }

    [Fact]
    public void AnEmptyIdIsNeverMatched()
    {
        var local = Profiles(LogoProfile(""));
        var portable = MediaProfilePortability.PortableProfiles(local)!;
        Assert.Equal(portable, MediaProfilePortability.RestoredProfiles(portable, local));
    }

    [Fact]
    public void AWatermarkTheImportedProfileChangedKeepsTheImportedChoice()
    {
        var local = Profiles(LogoProfile("a"));
        var edited = Parse(MediaProfilePortability.PortableProfiles(local)!);
        var switchedOff = Profiles(edited[0] with { Options = edited[0].Options with { Watermark = edited[0].Options.Watermark with { Kind = MediaImageWatermarkKind.Off } } });
        Assert.Equal(switchedOff, MediaProfilePortability.RestoredProfiles(switchedOff, local));
    }

    [Fact]
    public void AnUnchangedLocalProfileWithoutALogoIsNotTouched()
    {
        var plain = Profiles(new MediaImageProfile("a", "Plain", ProfileOptions()));
        Assert.Equal(plain, MediaProfilePortability.RestoredProfiles(plain, plain));
    }

    [Fact]
    public void UnreadableTextOnEitherSideReturnsThePortableTextAsIs()
    {
        var portable = Profiles(new MediaImageProfile("a", "Plain", ProfileOptions()));
        Assert.Equal(portable, MediaProfilePortability.RestoredProfiles(portable, "garbage"));
        Assert.Equal("garbage", MediaProfilePortability.RestoredProfiles("garbage", portable));
        Assert.Equal("{}", MediaProfilePortability.RestoredProfiles("{}", "[]"));
    }

    [Fact]
    public void RestoringAfterExportingRestoresEverythingTheLocalProfilesHad()
    {
        var local = Profiles(LogoProfile("a"), LogoProfile("b", kind: MediaImageWatermarkKind.Logo), new MediaImageProfile("c", "Plain", ProfileOptions()));
        var restored = MediaProfilePortability.RestoredProfiles(MediaProfilePortability.PortableProfiles(local)!, local);
        Assert.Equal(Parse(local), Parse(restored));
    }

    // MARK: Settings

    [Fact]
    public void TheOptionsDefaultToUpstreamsDefaultsInASettingsStore()
    {
        var options = MediaImageOptions.Load(Store());
        Assert.Equal(0.72, options.Quality, 9);
        Assert.Equal(1600, options.MaxDimension);
        Assert.Equal(MediaImageFormat.Jpeg, options.Format);
        Assert.True(options.StripMetadata);
        Assert.Equal(new MediaImageResizeMode(MediaImageResizeKind.MaxDimension, 1600, 1600, 1200, MediaImageExactResizeMode.Stretch), options.ResizeMode);
        Assert.Equal(MediaImageWatermark.Off, options.Watermark);
        Assert.Equal(MediaImageRenamePattern.Automatic, options.RenamePattern);
        Assert.Equal(MediaImageBackground.Transparent, options.Background);
        Assert.False(options.PreserveModificationDate);
        Assert.False(MediaImageOptions.LoadSaveInSubfolder(Store()));
    }

    [Fact]
    public void OptionsSavedToTheStoreLoadBackEqual()
    {
        var store = Store();
        var options = new MediaImageOptions(
            0.85, 2400, MediaImageFormat.Heic, false,
            new MediaImageResizeMode(MediaImageResizeKind.Exact, 2400, 640, 360, MediaImageExactResizeMode.Fill),
            new MediaImageWatermark(MediaImageWatermarkKind.TextAndLogo, "(c) me", @"C:\Logos\mine.png", MediaImageWatermarkPosition.Center, 0.8, 12, 0.25),
            new MediaImageRenamePattern("{name}_{index:03}"),
            MediaImageBackground.Black,
            true);
        options.Save(store);
        Assert.Equal(options, MediaImageOptions.Load(store));
    }

    [Fact]
    public void SavingWritesUpstreamsKeysWithTheirRawValues()
    {
        var store = Store();
        new MediaImageOptions(0.5, 900, MediaImageFormat.Pdf, false,
            MediaImageResizeMode.ForHeight(500),
            new MediaImageWatermark(MediaImageWatermarkKind.Logo, logoPath: "x.png", position: MediaImageWatermarkPosition.TopRight),
            new MediaImageRenamePattern("p"), MediaImageBackground.White, true).Save(store);
        Assert.Equal("pdf", store.GetString(DefaultsKey.MediaImageFormat));
        Assert.Equal("height", store.GetString(DefaultsKey.MediaImageResizeKind));
        Assert.Equal(500, store.GetInt(DefaultsKey.MediaImageResizeHeight));
        Assert.Equal("logo", store.GetString(DefaultsKey.MediaImageWatermarkKind));
        Assert.Equal("topRight", store.GetString(DefaultsKey.MediaImageWatermarkPosition));
        Assert.Equal("white", store.GetString(DefaultsKey.MediaImageBackground));
        Assert.Equal("p", store.GetString(DefaultsKey.MediaImageRenamePattern));
        Assert.Equal(900, store.GetInt(DefaultsKey.MediaImageMaxDimension));
        Assert.True(store.GetBool(DefaultsKey.MediaImagePreserveModificationDate));
        Assert.False(store.GetBool(DefaultsKey.MediaImageStripMetadata));
    }

    [Fact]
    public void ABrokenStoredValueFallsBackWhileLoading()
    {
        var store = Store();
        store.Set(DefaultsKey.MediaImageFormat, "bmp");
        store.Set(DefaultsKey.MediaImageResizeKind, "wild");
        store.Set(DefaultsKey.MediaImageWatermarkKind, "sparkle");
        store.Set(DefaultsKey.MediaImageQuality, 9.0);
        store.Set(DefaultsKey.MediaImageWatermarkMargin, -50);
        store.Set(DefaultsKey.MediaImageMaxDimension, 0);
        var options = MediaImageOptions.Load(store);
        Assert.Equal(MediaImageFormat.Jpeg, options.Format);
        Assert.Equal(MediaImageResizeKind.MaxDimension, options.ResizeMode.Kind);
        Assert.Equal(MediaImageWatermarkKind.Off, options.Watermark.Kind);
        Assert.Equal(1, options.Quality, 9);
        Assert.Equal(0, options.Watermark.Margin);
        Assert.Equal(1600, options.MaxDimension);
    }

    [Fact]
    public void ProfilesAreSavedAndLoadedThroughTheStore()
    {
        var store = Store();
        Assert.Empty(MediaImageProfile.LoadAll(store));
        MediaImageProfile.SaveAll(store, [new MediaImageProfile("a", " One ", ProfileOptions()), new MediaImageProfile("a", "", ProfileOptions())]);
        var loaded = MediaImageProfile.LoadAll(store);
        Assert.Equal(["One", "Profile 2"], loaded.Select(p => p.Name));
        Assert.NotEqual(loaded[0].Id, loaded[1].Id);
        Assert.Equal(ProfileOptions(), loaded[0].Options);
        Assert.StartsWith("[{\"id\":\"a\"", store.GetString(DefaultsKey.MediaImageProfiles));
    }

    [Fact]
    public void ProfilesThatCannotBeReadLoadAsAnEmptyList()
    {
        var store = Store();
        store.Set(DefaultsKey.MediaImageProfiles, "{broken");
        Assert.Empty(MediaImageProfile.LoadAll(store));
    }

    [Fact]
    public void ASelectedProfileIdAndTheSubfolderSwitchPersist()
    {
        var store = Store();
        Assert.Equal("", MediaImageProfile.LoadSelectedId(store));
        MediaImageProfile.SaveSelectedId(store, "abc");
        Assert.Equal("abc", MediaImageProfile.LoadSelectedId(store));
        MediaImageOptions.SaveSaveInSubfolder(store, true);
        Assert.True(MediaImageOptions.LoadSaveInSubfolder(store));
    }

    [Fact]
    public void ThePortableProfilesWorkOnWhatTheStoreHolds()
    {
        var store = Store();
        MediaImageProfile.SaveAll(store, [LogoProfile("a")]);
        var portable = MediaProfilePortability.PortableProfiles(store.GetString(DefaultsKey.MediaImageProfiles));
        Assert.NotNull(portable);
        Assert.DoesNotContain("mine.png", portable);
    }
}
