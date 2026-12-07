using System.Linq;
using BluetoothHeadphoneTest;
using Xunit;

public class RegistryTests
{
    [Theory]
    [InlineData("Momentum 4", "Momentum 4")]
    [InlineData("MOMENTUM 4", "Momentum 4")]
    [InlineData("Momentum 4 (Refurb)", "Momentum 4")]
    [InlineData("Momentum TW 4", "Momentum TW 4")]
    [InlineData("ACCENTUM", "ACCENTUM")]
    [InlineData("ACCENTUM PLUS", "ACCENTUM PLUS")]
    [InlineData("ACCENTUM PLUS usado", "ACCENTUM PLUS")]
    [InlineData("Headphones (HD 400U)", "Headphones (HD 400U)")]
    public void GetProfile_PicksTheRightModel(string windowsName, string expectedModel)
    {
        Assert.Equal(expectedModel, DeviceProfileRegistry.GetProfile(windowsName).ModelName);
    }

    [Fact]
    public void Accentum_And_AccentumPlus_HaveDifferentButtons()
    {
        var basic = DeviceProfileRegistry.GetProfile("ACCENTUM");
        var plus = DeviceProfileRegistry.GetProfile("ACCENTUM PLUS");
        Assert.False(basic.HasPreviousTrack || basic.HasNextTrack);
        Assert.True(plus.HasPreviousTrack && plus.HasNextTrack);
    }

    [Theory]
    [InlineData("Some Unknown Headset")]
    [InlineData("")]
    [InlineData(null)]
    public void UnknownBluetoothModel_RunsEveryTest(string name)
    {
        var p = DeviceProfileRegistry.GetProfile(name);
        Assert.True(p.HasBluetooth && p.HasPlayPause && p.HasPreviousTrack &&
                    p.HasNextTrack && p.HasVolumeUp && p.HasVolumeDown);
    }

    [Theory]
    [InlineData("MOMENTUM 4", "Momentum 4", true)]
    [InlineData("ACCENTUM PLUS usado", "ACCENTUM PLUS", false)]
    [InlineData("Mi ACCENTUM", "ACCENTUM", false)]
    public void FindProfile_FlagsGuessesForConfirmation(string name, string model, bool exact)
    {
        var p = DeviceProfileRegistry.FindProfile(name, out bool isExact);
        Assert.Equal(model, p.ModelName);
        Assert.Equal(exact, isExact);
    }

    [Theory]
    [InlineData("Some Unknown Headset")]
    [InlineData("Pixel 8")]
    [InlineData("")]
    [InlineData(null)]
    public void FindProfile_UnknownModelIsNotGuessed(string name)
    {
        Assert.Null(DeviceProfileRegistry.FindProfile(name, out bool exact));
        Assert.False(exact);
    }

    [Fact]
    public void GetProfileIfRegistered_OnlyExactNames()
    {
        Assert.NotNull(DeviceProfileRegistry.GetProfileIfRegistered("momentum 4"));
        Assert.Null(DeviceProfileRegistry.GetProfileIfRegistered("Momentum 4 (Refurb)"));
        Assert.Null(DeviceProfileRegistry.GetProfileIfRegistered(""));
    }

    [Fact]
    public void JackModels_OnlyHd400uHasAButton()
    {
        var jack = DeviceProfileRegistry.GetWiredProfiles();
        Assert.NotEmpty(jack);
        foreach (var p in jack)
        {
            Assert.False(p.HasBluetooth || p.HasPreviousTrack || p.HasNextTrack || p.HasVolumeUp || p.HasVolumeDown, p.ModelName);
            Assert.Equal(p.ModelName == "HD 400U", p.HasPlayPause);
        }
    }

    [Theory]
    [InlineData("Modelo que no existe")]
    [InlineData("")]
    [InlineData(null)]
    public void UnknownJackModel_HasNoButtonTests(string name)
    {
        var records = TestSession.BuildRecords(DeviceProfileRegistry.GetJackProfile(name));
        Assert.All(records, r => Assert.Equal(TestResult.NotApplicable, r.Result));
    }

    [Theory]
    [InlineData("Speakers/Headphones", true)]
    [InlineData("speakers / headphones", true)]
    [InlineData("Headphones", true)]
    [InlineData("Headphones (HD 400U)", false)]
    [InlineData("", false)]
    public void GenericWindowsNames(string name, bool expected)
    {
        Assert.Equal(expected, DeviceProfileRegistry.IsGenericAudioName(name));
    }

    [Fact]
    public void ModelNames_AreUnique()
    {
        var names = DeviceProfileRegistry.GetWiredProfiles().Select(p => p.ModelName.ToUpperInvariant()).ToList();
        Assert.Equal(names.Count, names.Distinct().Count());
    }
}
