using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// The line a client adds to the game's connection-failed panel (JoinHold.ConnectFailedNote): only a 1.x server turns a 2.x
/// client away for its version, so only that server's reply leaves a note; it shows only on the game's version refusal (never on
/// "server full", the join hold's refusal), and it is cleared as the next connection starts, so a join that worked, or a later
/// server, never shows an earlier server's note.
/// </summary>
public sealed class ConnectionNoteTests
{
    public ConnectionNoteTests() => JoinHold.Connecting();

    [Fact]
    public void ALegacyServersRefusalNamesItsVersionAndHowToJoin()
    {
        JoinHold.ServerVersion("1.4.4");
        string? note = JoinHold.ConnectFailedNote(ZNet.ConnectionStatus.ErrorVersion);
        Assert.NotNull(note);
        Assert.Contains("ProceduralRoads 1.4.4", note);
        Assert.DoesNotContain("Needed", note);
    }

    [Theory]
    [InlineData(ZNet.ConnectionStatus.ErrorFull)]
    [InlineData(ZNet.ConnectionStatus.ErrorPassword)]
    [InlineData(ZNet.ConnectionStatus.ErrorDisconnected)]
    public void OnlyTheVersionRefusalCarriesIt(ZNet.ConnectionStatus status)
    {
        JoinHold.ServerVersion("1.4.4");
        Assert.Null(JoinHold.ConnectFailedNote(status));
    }

    [Theory]
    [InlineData("2.0.0")]
    [InlineData("2.1.0")]
    public void AnotherTwoPointXServerLeavesNoNote(string version)
    {
        JoinHold.ServerVersion(version);
        Assert.Null(JoinHold.ConnectFailedNote(ZNet.ConnectionStatus.ErrorVersion));
    }

    [Fact]
    public void TheNextConnectionStartsWithoutTheLastServersNote()
    {
        JoinHold.ServerVersion("1.4.4");
        JoinHold.Connecting();
        Assert.Null(JoinHold.ConnectFailedNote(ZNet.ConnectionStatus.ErrorVersion));
    }
}
