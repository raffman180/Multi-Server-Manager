using Esm.Core;

namespace Esm.Tests;

public class SteamCmdTests
{
    [Theory]
    [InlineData("Success! App '4019830' fully installed.", false)]
    [InlineData("Success! App '4019830' already up to date.", true)]
    public void CompletionMessage_ConfirmedApp_ReportsWhetherChanged(string line, bool unchanged)
    {
        var result = new SteamCmd.UpdateOutput("4019830", new Progress<string>());
        result.Report(line);

        var message = result.CompletionMessage(0);

        Assert.Contains(unchanged ? Text.T("bereits aktuell", "already up to date") : Text.T("aktualisiert", "updated"), message);
    }

    [Theory]
    [InlineData("Update state (0x61) downloading, progress: 100.00", 0)]
    [InlineData("Success! App '443030' fully installed.", 0)]
    [InlineData("Success! App '4019830' fully installed.", 8)]
    public void CompletionMessage_UnconfirmedUpdate_Throws(string line, int exitCode)
    {
        var result = new SteamCmd.UpdateOutput("4019830", new Progress<string>());
        result.Report(line);

        Assert.Throws<InvalidOperationException>(() => result.CompletionMessage(exitCode));
    }

    [Fact]
    public void CompletionMessage_ErrorOverridesSuccess_PreservesSteamMessage()
    {
        var result = new SteamCmd.UpdateOutput("4019830", new Progress<string>());
        const string failure = "ERROR! Failed to install app '4019830'";
        result.Report(failure);
        result.Report("Success! App '4019830' fully installed.");

        var error = Assert.Throws<InvalidOperationException>(() => result.CompletionMessage(0));
        Assert.Equal(failure, error.Message);
    }

    [Fact]
    public async Task UpdateInstalledAsync_ServerBecameBusy_DoesNotLaunchSteamCmd()
    {
        using var temp = new TempDir();
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            SteamCmd.UpdateInstalledAsync(temp.File("missing.exe"), temp.Path, "4019830", null,
                () => throw new InvalidOperationException("running"), new Progress<string>()));
        Assert.Equal("running", error.Message);
    }
}
