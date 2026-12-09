using AiManager.Models;
using AiManager.Services;
using AiManager.ViewModels;
using Xunit;

namespace AiManager.Tests;

public sealed class RemoteControlTests
{
    [Fact]
    public void ClaudeProtocol_BuildsAndParsesRemoteControlMessages()
    {
        var reqOn = ClaudeProtocol.BuildRemoteControlRequest("rc_on_1", true);
        Assert.Contains("\"subtype\":\"remote_control\"", reqOn);
        Assert.Contains("\"enabled\":true", reqOn);

        var reqOff = ClaudeProtocol.BuildRemoteControlRequest("rc_off_1", false);
        Assert.Contains("\"enabled\":false", reqOff);

        var initJson = """
        {"type":"control_response","response":{"subtype":"success","request_id":"init_1","response":{"remote_control_available":true,"remote_control_auto_enable":true}}}
        """;
        var cap = Assert.Single(ClaudeProtocol.ParseStreamLine(initJson).OfType<RemoteControlCapabilitiesEvent>());
        Assert.True(cap.Available);
        Assert.True(cap.AutoEnable);

        var readyJson = """
        {"type":"system","subtype":"bridge_state","state":"ready","session_id":"s1"}
        """;
        var readyEv = Assert.Single(ClaudeProtocol.ParseStreamLine(readyJson).OfType<RemoteControlStateEvent>());
        Assert.True(readyEv.IsConnected);
        Assert.Equal("ready", readyEv.State);

        var urlResp = """
        {"type":"control_response","response":{"subtype":"success","request_id":"rc_on_1","response":{"session_url":"https://claude.ai/code/session_01XYZ"}}}
        """;
        var urlEv = Assert.Single(ClaudeProtocol.ParseStreamLine(urlResp).OfType<RemoteControlStateEvent>());
        Assert.True(urlEv.IsConnected);
        Assert.Equal("https://claude.ai/code/session_01XYZ", urlEv.SessionUrl);

        var offResp = """
        {"type":"control_response","response":{"subtype":"success","request_id":"rc_off_1"}}
        """;
        var offEv = Assert.Single(ClaudeProtocol.ParseStreamLine(offResp).OfType<RemoteControlStateEvent>());
        Assert.False(offEv.IsConnected);

        var errResp = """
        {"type":"control_response","response":{"subtype":"error","request_id":"rc_on_2","error":"Not logged in"}}
        """;
        var errEv = Assert.Single(ClaudeProtocol.ParseStreamLine(errResp).OfType<RemoteControlStateEvent>());
        Assert.False(errEv.IsConnected);
        Assert.Equal("Not logged in", errEv.ErrorMessage);
    }

    [Fact]
    public void ClaudeSettingsReader_ReadsRemoteControlAtStartup()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"ai-manager-rcset-{Guid.NewGuid():N}");
        var claudeRoot = Path.Combine(tempDir, ".claude");
        Directory.CreateDirectory(claudeRoot);
        try
        {
            File.WriteAllText(Path.Combine(claudeRoot, "settings.json"), """
            {
              "remoteControlAtStartup": true
            }
            """);

            var settings = ClaudeSettingsReader.Read(tempDir, claudeRoot);
            Assert.True(settings.RemoteControlAtStartup);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task AgentViewModel_TracksRemoteControlStateAndRejectsBedrock()
    {
        var agent = new AgentViewModel(
            new AgentRecord { Id = "a1", Name = "chat", WorkingDirectory = "/tmp" },
            _ => { },
            _ => { },
            action => action());

        Assert.Equal("remote", agent.RemoteControlButtonLabel);
        Assert.False(agent.IsRemoteControlConnected);

        agent.ApplyStreamEventForTesting(new RemoteControlStateEvent(string.Empty, null, "connecting", null));
        Assert.True(agent.IsRemoteControlConnecting);
        Assert.Equal("remote \u25d0", agent.RemoteControlButtonLabel);

        agent.ApplyStreamEventForTesting(new RemoteControlStateEvent("rc_on_1", true, "connected", "https://claude.ai/code/session_123"));
        Assert.True(agent.IsRemoteControlConnected);
        Assert.False(agent.IsRemoteControlConnecting);
        Assert.Equal("remote \u25cf", agent.RemoteControlButtonLabel);
        Assert.Equal("https://claude.ai/code/session_123", agent.RemoteControlUrl);

        await agent.SetRemoteControlAsync(true, "claude", announceUrl: true);
        var notice = Assert.Single(agent.Items.OfType<UserMessageItem>());
        Assert.True(notice.IsSystemNotice);
        Assert.Contains("https://claude.ai/code/session_123", notice.Text);

        agent.ApplyStreamEventForTesting(new RemoteControlStateEvent("rc_off_1", false, "disconnected", null));
        Assert.False(agent.IsRemoteControlConnected);
        Assert.Null(agent.RemoteControlUrl);
        Assert.Equal("remote", agent.RemoteControlButtonLabel);

        agent.IsBedrock = true;
        await agent.SetRemoteControlAsync(true, "claude");
        Assert.Contains("Bedrock", agent.ErrorMessage);
        Assert.False(agent.IsRemoteControlConnected);
    }

    [Fact]
    public async Task MainViewModel_ShowsRemoteControlSlashCommandAndPersistsSetting()
    {
        var root = Path.Combine(Path.GetTempPath(), $"ai-manager-rcvm-{Guid.NewGuid():N}");
        var workDir = Path.Combine(root, "work");
        var claudeRoot = Path.Combine(root, "claude");
        var archiveDir = Path.Combine(root, "archive");
        var metaPath = Path.Combine(root, "meta.json");
        var cachePath = Path.Combine(root, "cache.json");
        Directory.CreateDirectory(workDir);
        Directory.CreateDirectory(claudeRoot);
        try
        {
            var store = new AgentStore(
                Path.Combine(root, "agents.json"),
                Path.Combine(root, "config.json"),
                Path.Combine(root, "slash.json"),
                Path.Combine(root, "models.json"));

            var catalog = new ClaudeSessionCatalog(claudeRoot, archiveDir, metaPath, cachePath);
            var vm = new MainViewModel(store, catalog);

            vm.InputText = "/rem";
            Assert.True(vm.IsSlashPopupOpen);
            Assert.Contains(vm.FilteredSlashCommands, c => c.Name == "remote-control");

            vm.OpenSettings();
            vm.SetSettingsAutoRemoteControl("false");
            vm.SaveSettings();

            var reloadedConfig = store.LoadConfig();
            Assert.False(reloadedConfig.AutoRemoteControl);
            await vm.ShutdownAllAsync();
        }
        finally
        {
            await Task.Delay(50);
            Directory.Delete(root, recursive: true);
        }
    }
}
