
using VoltManager.Features.Power;

namespace VoltManager.Tests;

public class PowerPlanParameterServiceTests
{
    [Fact]
    public void Read_failures_retain_a_marker_instead_of_exposing_the_command_error()
    {
        const string guid = PowerPlanService.BalancedGuid;
        var power = new PowerPlanService(TestSettings.Create(), () => Guid.Parse(guid), args => args == "/list"
            ? $"Power Scheme GUID: {guid}  (Balanced) *"
            : throw new InvalidOperationException("FAKE-PRIVATE-COMMAND-OUTPUT"));
        var service = new PowerPlanParameterService(power);
        Assert.Equal("read_failed", service.GetPlanTimeouts(guid).Error);
        Assert.Equal("read_failed", service.GetPlanParameters(guid).Error);
    }

    [Fact]
    public void GetPlanTimeouts_reads_display_brightness_percentages()
    {
        const string guid = PowerPlanService.BalancedGuid;
        var commands = new List<string>();
        string RunPowercfg(string args)
        {
            commands.Add(args);
            return args switch
            {
                "/list" => $"Power Scheme GUID: {guid}  (Balanced) *",
                $"/qh {guid}" => TimeoutOutput(includeBrightness: true),
                _ => throw new InvalidOperationException(args),
            };
        }

        var power = new PowerPlanService(TestSettings.Create(), () => Guid.Parse(guid), RunPowercfg);
        var service = new PowerPlanParameterService(power);

        var result = service.GetPlanTimeouts(guid);

        Assert.Equal(80, result.DisplayBrightnessAc);
        Assert.Equal(35, result.DisplayBrightnessDc);
        Assert.Equal(300, result.DisplayTimeoutAc);
        Assert.Equal(300, result.SleepTimeoutDc);
        Assert.Equal("Balanced", result.PlanName);
        Assert.Equal(new[] { "/list", $"/qh {guid}" }, commands);
        Assert.Null(result.Error);
    }

    [Fact]
    public void GetPlanTimeouts_leaves_display_brightness_null_when_setting_is_absent()
    {
        const string guid = PowerPlanService.BalancedGuid;
        string RunPowercfg(string args)
        {
            if (args == "/list")
                return $"Power Scheme GUID: {guid}  (Balanced) *";
            if (args == $"/qh {guid}")
                return TimeoutOutput(includeBrightness: false);
            return "";
        }

        var power = new PowerPlanService(TestSettings.Create(), () => Guid.Parse(guid), RunPowercfg);
        var service = new PowerPlanParameterService(power);

        var result = service.GetPlanTimeouts(guid);

        Assert.Null(result.DisplayBrightnessAc);
        Assert.Null(result.DisplayBrightnessDc);
        Assert.Null(result.Error);
    }

    [Fact]
    public void GetPlanParameters_reads_hidden_values_and_ignores_incomplete_settings()
    {
        const string guid = PowerPlanService.BalancedGuid;
        string RunPowercfg(string args) => args switch
        {
            "/list" => $"Power Scheme GUID: {guid}  (Balanced) *",
            $"/qh {guid}" =>
                $"Power Scheme GUID: {guid}  (Balanced)\n"
                + "  Subgroup GUID: 54533251-82be-4824-96c1-47b60b740d00\n"
                + Setting("36687f9e-e3a5-4dbf-b1dc-15eb381c6863", 60, 80)
                + "    Power Setting GUID: 0cc5b647-c1df-4637-891a-dec35c318583\n"
                + "      Maximum Possible Setting: 0x00000064\n"
                + "    Current AC Power Setting Index: 0x00000031\n"
                + Setting("bc5038f7-23e0-4960-96da-33abaf5935ec", 95, 85),
            _ => throw new InvalidOperationException(args),
        };
        var service = new PowerPlanParameterService(
            new PowerPlanService(TestSettings.Create(), () => Guid.Parse(guid), RunPowercfg));

        var result = service.GetPlanParameters();

        Assert.Null(result.Error);
        Assert.True(result.ProcessorEppSupported);
        Assert.Equal(60, result.ProcessorEppAc);
        Assert.Equal(80, result.ProcessorEppDc);
        Assert.False(result.CoreParkingSupported);
        Assert.Equal(85, result.ProcessorMaxDc);
    }

    [Fact]
    public void SetPlanParameter_displayBrightness_uses_video_brightness_setting_and_clamps_range()
    {
        const string guid = PowerPlanService.BalancedGuid;
        var commands = new List<string>();
        string RunPowercfg(string args)
        {
            commands.Add(args);
            if (args == "/list")
                return $"Power Scheme GUID: {guid}  (Balanced) *";
            if (args.StartsWith("/qh ", StringComparison.Ordinal))
            {
                return """
    Minimum Possible Setting: 0x00000000
    Maximum Possible Setting: 0x00000064
    Current AC Power Setting Index: 0x00000064
    Current DC Power Setting Index: 0x00000000
""";
            }
            return "";
        }

        var power = new PowerPlanService(TestSettings.Create(), () => Guid.Parse(guid), RunPowercfg);
        var service = new PowerPlanParameterService(power);

        bool ok = service.SetPlanParameter(guid, "displayBrightness", 150, -5);

        Assert.True(ok);
        Assert.Contains($"/setacvalueindex {guid} 7516b95f-f776-4464-8c53-06167f40cc99 aded5e82-b909-4619-9949-f5d71dac0bcb 100", commands);
        Assert.Contains($"/setdcvalueindex {guid} 7516b95f-f776-4464-8c53-06167f40cc99 aded5e82-b909-4619-9949-f5d71dac0bcb 0", commands);
    }

    [Fact]
    public void TryParseCurrentIndexes_parses_localized_italian_powercfg_output()
    {
        const string output = """
GUID combinazione risparmio energia: 906662eb-8c87-46e1-9ff1-9548cb110d77  (Risparmio di energia)
  GUID sottogruppo: 7516b95f-f776-4464-8c53-06167f40cc99  (Schermo)
    GUID impostazioni risparmio energia: 3c0bc021-c8a8-4e07-a973-6b14cbcb2b7e  (Disattiva schermo dopo)
      Minima impostazione possibile: 0x00000000
      Massima impostazione possibile: 0xffffffff
      Incremento impostazioni possibile: 0x00000001
    Indice impostazione alimentazione CA corrente: 0x0000012c
    Indice impostazione alimentazione CC corrente: 0x00000078
""";

        bool ok = PowerPlanParameterService.TryParseCurrentIndexes(output, out int ac, out int dc);

        Assert.True(ok);
        Assert.Equal(300, ac);
        Assert.Equal(120, dc);
    }

    [Fact]
    public void TryParseCurrentIndexes_uses_final_hex_values_for_hidden_settings()
    {
        const string output = """
Power Scheme GUID: 00000000-0000-0000-0000-000000000000
  Power Setting GUID: 36687f9e-e3a5-4dbf-b1dc-15eb381c6863
    Minimum Possible Setting: 0x00000000
    Maximum Possible Setting: 0x00000064
    Possible Settings increment: 0x00000001
    Current AC Power Setting Index: 0x0000003c
    Current DC Power Setting Index: 0x00000050
""";

        bool ok = PowerPlanParameterService.TryParseCurrentIndexes(output, out int ac, out int dc);

        Assert.True(ok);
        Assert.Equal(60, ac);
        Assert.Equal(80, dc);
    }

    [Theory]
    [InlineData("")]
    [InlineData("nessun indice disponibile")]
    [InlineData("solo un valore 0x00000001")]
    public void TryParseCurrentIndexes_rejects_incomplete_output(string output)
    {
        Assert.False(PowerPlanParameterService.TryParseCurrentIndexes(output, out _, out _));
    }

    private static string TimeoutOutput(bool includeBrightness)
        => $"GUID combinazione risparmio energia: {PowerPlanService.BalancedGuid} (Bilanciato)\n"
            + "  GUID sottogruppo: 7516b95f-f776-4464-8c53-06167f40cc99 (Schermo)\n"
            + Setting("3c0bc021-c8a8-4e07-a973-6b14cbcb2b7e", 300, 120)
            + (includeBrightness ? Setting("aded5e82-b909-4619-9949-f5d71dac0bcb", 80, 35) : "")
            + "  GUID sottogruppo: 238c9fa8-0aad-41ed-83f4-97be242c8f20 (Sospensione)\n"
            + Setting("29f6c1db-86da-48c5-9fdb-f2b67b1f44da", 600, 300);

    private static string Setting(string guid, int ac, int dc)
        => $"    GUID impostazioni risparmio energia: {guid}\n"
            + "      Minima impostazione possibile: 0x00000000\n"
            + "      Massima impostazione possibile: 0xffffffff\n"
            + $"    Indice impostazione alimentazione CA corrente: 0x{ac:x8}\n"
            + $"    Indice impostazione alimentazione CC corrente: 0x{dc:x8}\n";
}
