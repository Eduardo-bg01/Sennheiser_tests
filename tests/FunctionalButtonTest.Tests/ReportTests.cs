using System;
using System.IO;
using System.Linq;
using System.Text;
using BluetoothHeadphoneTest;
using Xunit;

// SaveReport usa el directorio actual: no correr en paralelo.
[assembly: CollectionBehavior(DisableTestParallelization = true)]

public class ReportTests
{
    static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !Directory.Exists(Path.Combine(dir.FullName, "tests", "fixtures")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new DirectoryNotFoundException("tests/fixtures");
    }

    static string GoldenPath => Path.Combine(RepoRoot(), "tests", "fixtures", "Prueba_golden.txt");

    // Mismo escenario que lee scripts/test_pipeline.py desde Prueba_golden.txt.
    static TestSession GoldenSession()
    {
        var s = new TestSession();
        s.ApplyProfile(DeviceProfileRegistry.GetProfile("ACCENTUM"));
        s.SelectedDevice = new BluetoothDeviceInfo { Name = "ACCENTUM", Address = "AA:BB:CC:DD:EE:FF" };
        var t = new DateTime(2026, 12, 7, 10, 0, 0);
        s.RecordForStep(1).Result = TestResult.Pass; s.RecordForStep(1).Timestamp = t.AddSeconds(5);
        s.RecordForStep(2).Result = TestResult.Fail; s.RecordForStep(2).Timestamp = t.AddSeconds(30);
        s.RecordForStep(3).Result = TestResult.Pass; s.RecordForStep(3).Timestamp = t.AddSeconds(55);
        return s;
    }

    static string[] WithoutDate(string text) =>
        text.Replace("\r\n", "\n").Split('\n').Where(l => !l.StartsWith("Fecha")).ToArray();

    [Fact]
    public void ReportText_MatchesGoldenFileThatPythonParses()
    {
        string actual = GoldenSession().BuildReportText();
        if (Environment.GetEnvironmentVariable("UPDATE_GOLDEN") == "1")
            File.WriteAllText(GoldenPath, actual.Replace("\r\n", "\n"), new UTF8Encoding(true));
        Assert.Equal(WithoutDate(File.ReadAllText(GoldenPath)), WithoutDate(actual));
    }

    [Fact]
    public void SaveReport_KeepsOnlyTheLatestReport()
    {
        string work = Directory.CreateTempSubdirectory("fbt").FullName;
        string old = Directory.GetCurrentDirectory();
        try
        {
            Directory.SetCurrentDirectory(work);
            var first = GoldenSession();
            first.SaveReport();

            var second = GoldenSession();
            second.SelectedDevice = new BluetoothDeviceInfo
            {
                Name = "Headphone", Address = "JACK", ConnectionType = DeviceConnectionType.WiredJack,
                SelectedJackModel = "HD 550 / 560S / 569 / 599 / 600 / 650 / 660S2"
            };
            second.SaveReport();

            var files = Directory.GetFiles(work, "Prueba_*.txt");
            Assert.Single(files);
            Assert.Contains("HD 550 _ 560S", Path.GetFileName(files[0]));
            Assert.StartsWith("Dispositivo : HD 550 / 560S", File.ReadAllText(files[0]).TrimStart('﻿'));
            Assert.Single(Directory.GetFiles(AppContext.BaseDirectory, "Prueba_*.txt"));
        }
        finally
        {
            Directory.SetCurrentDirectory(old);
            foreach (var f in Directory.GetFiles(AppContext.BaseDirectory, "Prueba_*.txt")) File.Delete(f);
            Directory.Delete(work, true);
        }
    }
}
