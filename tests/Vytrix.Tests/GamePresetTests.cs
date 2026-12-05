using System.IO;
using Vytrix.Services;
using Xunit;

namespace Vytrix.Tests;

/// <summary>Fortnite, Roblox and VALORANT: finding their launchers and recognising their game processes.</summary>
public class GamePresetTests
{
    [Fact]
    public void Fortnite_launches_through_the_epic_uri_from_its_manifest()
    {
        const string manifest = """{ "DisplayName": "Fortnite", "AppName": "Fortnite", "CatalogNamespace": "fn", "CatalogItemId": "4fe75bbc5a674f4f9b356b5c90567da5", "InstallLocation": "C:\\Program Files\\Epic Games\\Fortnite" }""";
        Assert.Equal("com.epicgames.launcher://apps/fn%3A4fe75bbc5a674f4f9b356b5c90567da5%3AFortnite?action=launch&silent=true", GamePresets.EpicUri(manifest, "Fortnite"));
        Assert.Null(GamePresets.EpicUri(manifest, "VALORANT"));
        Assert.Null(GamePresets.EpicUri("""{ "DisplayName": "Fortnite" }""", "Fortnite"));
    }

    [Fact]
    public void Valorant_uses_the_riot_client_from_its_install_list()
    {
        const string installs = """{ "associated_client": {}, "rc_default": "C:/Riot Games/Riot Client/RiotClientServices.exe" }""";
        Assert.Equal(@"C:\Riot Games\Riot Client\RiotClientServices.exe", GamePresets.RiotClientFrom(installs));
        Assert.Null(GamePresets.RiotClientFrom("{}"));
    }

    [Fact]
    public void The_three_games_are_always_recognised()
    {
        var known = GameWatcher.KnownGames();
        Assert.Contains("FortniteClient-Win64-Shipping.exe", known);
        Assert.Contains("RobloxPlayerBeta.exe", known);
        Assert.Contains("VALORANT-Win64-Shipping.exe", known);
        Assert.Equal("Fortnite", GameWatcher.FriendlyName("FortniteClient-Win64-Shipping.exe"));
        Assert.Equal("VALORANT", GameWatcher.FriendlyName("VALORANT-Win64-Shipping.exe"));
    }

    [Fact]
    public void A_preset_profile_follows_the_game_process_not_the_launcher()
    {
        var p = GamePresets.ById("valorant")!;
        var gp = new GameProfile { Name = p.Name, Preset = p.Id, GameProcess = p.GameProcess };
        Assert.Equal("VALORANT-Win64-Shipping.exe", gp.ProcessExe);
        Assert.Same(p, gp.PresetInfo);
        Assert.Equal("game.exe", new GameProfile { ExePath = @"C:\Games\game.exe" }.ProcessExe);
    }

    [Fact]
    public void Detection_never_throws()
    {
        foreach (var p in GamePresets.All)
        {
            var r = GamePresets.Detect(p);
            Assert.False(string.IsNullOrWhiteSpace(r.Where));
            if (r.Installed) Assert.True(r.Uri is not null || File.Exists(r.Exe));
        }
    }
}
