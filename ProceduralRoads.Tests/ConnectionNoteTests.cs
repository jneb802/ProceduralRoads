using System.Linq;
using Valheim.Testing.Doubles;
using Xunit;

namespace ProceduralRoads.Tests;

/// <summary>
/// The line a client adds to the game's connection-failed panel (JoinHold.ConnectFailedNote): only a 1.x server turns a 2.x
/// client away for its version, so only that server's reply leaves a version note, shown only on the game's version refusal; a
/// server that holds joins for its roads says why before it refuses, shown only on "server full"; and the note is cleared as the
/// next connection starts, so a join that worked, or a later server, never shows an earlier server's note.
/// </summary>
public sealed class ConnectionNoteTests
{
    public ConnectionNoteTests() => JoinHold.Connecting(Server());

    private static ZRpc Server() => new(new ZSteamSocket(76561190000000001));

    /// <summary>What the client hears when the server says <paramref name="hold"/> on a new connection.</summary>
    private static void Held(int hold)
    {
        var atServer = new ZSteamSocket(76561190000000002);
        var atClient = new ZSteamSocket(76561190000000001);
        SocketDouble.Link(atServer, atClient);
        ZRpc server = new(atServer), client = new(atClient);
        JoinHold.Connecting(client);
        server.Invoke(JoinHold.HeldRpc, hold);
        client.Update(0f);
        Assert.Empty(client.Exceptions);
    }

    /// <summary>Each hold has a short line of its own that says to try again; it stands under "server full" alone, and the next
    /// connection starts without it. A hold this client does not know leaves the game's message alone.</summary>
    [Fact]
    public void EachHoldHasItsOwnLineUnderServerFullAlone()
    {
        var holds = System.Enum.GetValues(typeof(JoinHold.Hold)).Cast<JoinHold.Hold>().Where(h => h != JoinHold.Hold.None).ToList();
        var lines = new System.Collections.Generic.List<string>();
        foreach (JoinHold.Hold hold in holds)
        {
            Held((int)hold);
            string? line = JoinHold.ConnectFailedNote(ZNet.ConnectionStatus.ErrorFull);
            Assert.NotNull(line);
            Assert.Contains("Try again", line);
            Assert.True(line!.Length <= 80, line);
            lines.Add(line);
            Assert.Null(JoinHold.ConnectFailedNote(ZNet.ConnectionStatus.ErrorVersion));
            Assert.Null(JoinHold.ConnectFailedNote(ZNet.ConnectionStatus.ErrorDisconnected));
        }
        Assert.Equal(lines.Count, lines.Distinct().Count());
        JoinHold.Connecting(Server());
        Assert.Null(JoinHold.ConnectFailedNote(ZNet.ConnectionStatus.ErrorFull));
        foreach (int unknown in new[] { 0, -1, 99 })
        {
            Held(unknown);
            Assert.Null(JoinHold.ConnectFailedNote(ZNet.ConnectionStatus.ErrorFull));
        }
    }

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
        JoinHold.Connecting(Server());
        Assert.Null(JoinHold.ConnectFailedNote(ZNet.ConnectionStatus.ErrorVersion));
    }
}
