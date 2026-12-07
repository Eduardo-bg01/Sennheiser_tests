using System;
using System.Linq;
using BluetoothHeadphoneTest;
using Xunit;

public class SessionTests
{
    static readonly string[] RowOrder =
        { "Conexión Bluetooth", "Play / Pausa", "Anterior", "Siguiente", "Subir Volumen", "Bajar Volumen" };

    static TestSession SessionFor(string btModel)
    {
        var s = new TestSession();
        s.ApplyProfile(DeviceProfileRegistry.GetProfile(btModel));
        return s;
    }

    [Fact]
    public void Records_AlwaysSixInFixedOrder()
    {
        foreach (var p in DeviceProfileRegistry.GetWiredProfiles().Append(DeviceProfileRegistry.GetProfile("Momentum 4")))
            Assert.Equal(RowOrder, TestSession.BuildRecords(p).Select(r => r.Name));
    }

    [Fact]
    public void Records_FollowProfileFlags()
    {
        var r = SessionFor("ACCENTUM").Records;
        Assert.Equal(new[] { true, true, false, false, true, true }, r.Select(x => x.IsApplicable));
    }

    [Fact]
    public void RecordForStep_SkipsNotApplicableRows()
    {
        var s = SessionFor("ACCENTUM");
        Assert.Equal("Conexión Bluetooth", s.RecordForStep(1).Name);
        Assert.Equal("Play / Pausa", s.RecordForStep(2).Name);
        Assert.Equal("Subir Volumen", s.RecordForStep(3).Name);
        Assert.Equal("Bajar Volumen", s.RecordForStep(4).Name);
        Assert.Throws<ArgumentOutOfRangeException>(() => s.RecordForStep(5));
        Assert.Throws<ArgumentOutOfRangeException>(() => s.RecordForStep(0));
    }

    [Fact]
    public void RecordForStep_JackWithButton()
    {
        var s = new TestSession();
        s.ApplyProfile(DeviceProfileRegistry.GetJackProfile("HD 400U"));
        Assert.Equal("Play / Pausa", s.RecordForStep(1).Name);
        Assert.Throws<ArgumentOutOfRangeException>(() => s.RecordForStep(2));
    }

    [Fact]
    public void AllPassed_IgnoresNotApplicable_ButNotPending()
    {
        var s = SessionFor("ACCENTUM");
        foreach (var r in s.Records.Where(r => r.IsApplicable)) r.Result = TestResult.Pass;
        Assert.True(s.AllPassed);

        s.RecordForStep(3).Result = TestResult.Pending;
        Assert.False(s.AllPassed);

        s.RecordForStep(3).Result = TestResult.Fail;
        Assert.False(s.AllPassed);
    }

    [Fact]
    public void HasActivity_NotApplicableRowsDoNotCount()
    {
        var s = SessionFor("ACCENTUM");
        Assert.False(s.HasActivity);

        s.CurrentTestIndex = 1;
        Assert.False(s.HasActivity);

        s.RecordForStep(1).Result = TestResult.Pass;
        Assert.True(s.HasActivity);
    }

    [Fact]
    public void HasActivity_AfterFirstTest()
    {
        var s = SessionFor("Momentum 4");
        s.CurrentTestIndex = 2;
        Assert.True(s.HasActivity);
    }

    [Fact]
    public void Reset_ClearsResults()
    {
        var s = SessionFor("Momentum 4");
        s.RecordForStep(1).Result = TestResult.Fail;
        s.CurrentTestIndex = 3;
        s.Reset();
        Assert.Equal(0, s.CurrentTestIndex);
        Assert.All(s.Records, r => Assert.Equal(TestResult.Pending, r.Result));
    }

    [Fact]
    public void DisplayName_UsesJackModelForWiredDevices()
    {
        var s = new TestSession
        {
            SelectedDevice = new BluetoothDeviceInfo
            {
                Name = "Headphone (Realtek(R) Audio)", Address = "JACK",
                ConnectionType = DeviceConnectionType.WiredJack, SelectedJackModel = "RS 195"
            }
        };
        Assert.Equal("RS 195", s.GetDisplayName());
    }
}
