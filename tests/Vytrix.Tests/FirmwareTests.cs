using Vytrix.Services;
using Xunit;

namespace Vytrix.Tests;

/// <summary>BIOS/firmware advisor: part-number parsing, channels, Resizable BAR support and the suggestions.</summary>
public class FirmwareTests
{
    [Theory]
    [InlineData("F4-3200C16-16GVK", 3200)]          // G.Skill DDR4
    [InlineData("F5-6000J3038F16G", 6000)]          // G.Skill DDR5
    [InlineData("CMK32GX4M2E3200C16", 3200)]        // Corsair
    [InlineData("CMH32GX5M2B6000C30", 6000)]
    [InlineData("KF436C17BBK2/32", 3600)]           // Kingston FURY DDR4
    [InlineData("KF560C36BBEK2-32", 6000)]          // Kingston FURY DDR5
    [InlineData("BL2K16G36C16U4B", 3600)]           // Crucial Ballistix
    [InlineData("CP2K16G60C36U5B", 6000)]           // Crucial Pro DDR5
    [InlineData("TF3D416G3200HC16F01", 3200)]       // TeamGroup
    [InlineData("M378A2K43CB1-CTD", null)]          // Samsung OEM: no speed in the number
    [InlineData("", null)]
    public void Rated_speed_comes_from_the_part_number(string part, int? expected) =>
        Assert.Equal(expected, Firmware.SpeedFromPartNumber(part));

    [Theory]
    [InlineData("DIMM_A2", "BANK 1", 'A')]
    [InlineData("DIMM_B2", "BANK 3", 'B')]
    [InlineData("ChannelB-DIMM0", "BANK 2", 'B')]
    [InlineData("DIMM 1", "P0 CHANNEL A", 'A')]
    [InlineData("Controller0-ChannelA", "BANK 0", 'A')]
    [InlineData("DIMM0", "BANK 0", null)]
    public void Channel_comes_from_the_slot_name(string slot, string bank, char? expected) =>
        Assert.Equal(expected, Firmware.ChannelOf(slot, bank));

    [Theory]
    [InlineData("NVIDIA GeForce RTX 5060", true)]
    [InlineData("NVIDIA GeForce RTX 3070", true)]
    [InlineData("NVIDIA GeForce RTX 2080 SUPER", false)]
    [InlineData("NVIDIA GeForce GTX 1660", false)]
    [InlineData("AMD Radeon RX 6700 XT", true)]
    [InlineData("AMD Radeon RX 5700", false)]
    [InlineData("Intel(R) Arc(TM) A770 Graphics", true)]
    [InlineData(null, false)]
    public void Resizable_bar_support_by_card(string? gpu, bool expected) =>
        Assert.Equal(expected, Firmware.GpuSupportsResizableBar(gpu));

    private static FirmwareReport Report(IReadOnlyList<RamModule> mem, bool? rebar = true, bool uefi = true, DateTime? bios = null, bool? virt = true, string gpu = "NVIDIA GeForce RTX 4070") =>
        new("American Megatrends Inc.", "1234", bios ?? DateTime.Now.AddMonths(-3), "ASUSTeK COMPUTER INC.", "ROG STRIX B550-F GAMING", uefi, true, virt,
            "AMD Ryzen 7 5800X3D 8-Core Processor", mem, gpu, rebar, "");

    private static RamModule Ram(string slot, int configured, string part = "F4-3600C16-16GVKC", long gb = 16) =>
        new(slot, "BANK", gb * 1024 * 1024 * 1024, 2133, configured, 26, "G Skill Intl", part);

    [Fact]
    public void A_well_set_up_pc_gets_no_firmware_suggestions()
    {
        var s = Advisor.FirmwareChecks(Report([Ram("DIMM_A2", 3600), Ram("DIMM_B2", 3600)]));
        Assert.Empty(s);
    }

    [Fact]
    public void Memory_below_its_rated_speed_asks_for_the_profile_with_board_specific_steps()
    {
        var s = Advisor.FirmwareChecks(Report([Ram("DIMM_A2", 2133), Ram("DIMM_B2", 2133)]));
        var xmp = Assert.Single(s, x => x.Id == "fw.xmp");
        Assert.Equal(SuggestionLevel.Important, xmp.Level);
        Assert.Contains("rated 3600", xmp.Finding);
        Assert.Contains(xmp.Steps, step => step.Contains("D.O.C.P.") && step.Contains("Ai Tweaker"));   // ASUS menu path
        Assert.Equal(SuggestionAction.Firmware, xmp.Action);
    }

    [Fact]
    public void Unknown_part_numbers_at_baseline_speed_get_a_softer_check()
    {
        var s = Advisor.FirmwareChecks(Report([Ram("DIMM_A2", 2133, "M378A2K43CB1-CTD"), Ram("DIMM_B2", 2133, "M378A2K43CB1-CTD")]));
        Assert.Contains(s, x => x.Id == "fw.xmp-maybe" && x.Level == SuggestionLevel.Recommended);
        Assert.DoesNotContain(s, x => x.Id == "fw.xmp");
    }

    [Fact]
    public void One_module_or_one_channel_is_flagged()
    {
        Assert.Contains(Advisor.FirmwareChecks(Report([Ram("DIMM_A2", 3600)])), x => x.Id == "fw.singlechannel");
        Assert.Contains(Advisor.FirmwareChecks(Report([Ram("DIMM_A1", 3600), Ram("DIMM_A2", 3600)])), x => x.Id == "fw.samechannel");
    }

    [Fact]
    public void Resizable_bar_off_on_a_supported_card_is_suggested_but_not_on_older_cards()
    {
        Assert.Contains(Advisor.FirmwareChecks(Report([Ram("DIMM_A2", 3600), Ram("DIMM_B2", 3600)], rebar: false)), x => x.Id == "fw.rebar");
        Assert.DoesNotContain(Advisor.FirmwareChecks(Report([Ram("DIMM_A2", 3600), Ram("DIMM_B2", 3600)], rebar: false, gpu: "NVIDIA GeForce GTX 1080")), x => x.Id == "fw.rebar");
        Assert.DoesNotContain(Advisor.FirmwareChecks(Report([Ram("DIMM_A2", 3600), Ram("DIMM_B2", 3600)], rebar: null)), x => x.Id == "fw.rebar");   // unknown isn't "off"
    }

    [Fact]
    public void Old_bios_legacy_boot_and_virtualization_are_optional_notes()
    {
        var s = Advisor.FirmwareChecks(Report([Ram("DIMM_A2", 3600), Ram("DIMM_B2", 3600)], uefi: false, bios: DateTime.Now.AddYears(-4), virt: false));
        Assert.All(s.Where(x => x.Id is "fw.legacy" or "fw.biosage" or "fw.virt"), x => Assert.Equal(SuggestionLevel.Optional, x.Level));
        Assert.Equal(3, s.Count(x => x.Id is "fw.legacy" or "fw.biosage" or "fw.virt"));
        Assert.Contains(s.Single(x => x.Id == "fw.virt").Steps, step => step.Contains("SVM Mode"));
    }

    [Fact]
    public void Every_maker_has_menu_paths_for_every_setting()
    {
        foreach (var maker in new[] { "ASUS", "MSI", "Gigabyte", "ASRock", "" })
            foreach (var setting in new[] { "xmp", "rebar", "svm", "vtx" })
                Assert.Equal(3, Advisor.Steps(maker, setting).Length);
    }
}
