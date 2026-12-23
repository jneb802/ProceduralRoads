using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using HarmonyLib;

namespace ProceduralRoads
{
    [HarmonyPatch(typeof(ZNet), nameof(ZNet.OnNewConnection))]
    public static class RegisterAndCheckVersion
    {
        private static void Prefix(ZNetPeer peer, ref ZNet __instance)
        {
            // A client's new connection: nothing an earlier server said about versions is shown for this one.
            if (!__instance.IsServer()) JoinHold.Connecting();
            // Register version check call
            ProceduralRoadsPlugin.ProceduralRoadsLogger.LogDebug("Registering version RPC handler");
            peer.m_rpc.Register($"{ProceduralRoadsPlugin.ModName}_VersionCheck",
                new Action<ZRpc, ZPackage>(RpcHandlers.RPC_ProceduralRoads_Version));
            PlayerRoadSync.RegisterPeerRpcs(peer, __instance.IsServer());

            // Make calls to check versions
            ProceduralRoadsPlugin.ProceduralRoadsLogger.LogDebug("Invoking version check");
            ZPackage zpackage = new();
            zpackage.Write(RpcHandlers.LocalVersion);
            peer.m_rpc.Invoke($"{ProceduralRoadsPlugin.ModName}_VersionCheck", zpackage);
        }
    }

    [HarmonyPatch(typeof(ZNet), nameof(ZNet.RPC_PeerInfo))]
    public static class VerifyClient
    {
        private static bool Prefix(ZRpc rpc, ZPackage pkg, ref ZNet __instance)
        {
            if (!__instance.IsServer()) return true;
            // A modded client's version reply is queued before PeerInfo.
            RpcHandlers.OtherVersionPeers.TryGetValue(rpc, out string? version);
            if (JoinHold.Refuse(rpc, version)) return false;
            if (RpcHandlers.ValidatedPeers.Contains(rpc)) return true;
            string mod = ProceduralRoadsPlugin.ModName;
            ProceduralRoadsPlugin.ProceduralRoadsLogger.LogInfo(version != null
                ? $"A peer with {mod} {version} joined: it receives the roads as vanilla terrain"
                : $"A peer without {mod} joined: it receives the roads as vanilla terrain");
            return true;
        }

        private static void Postfix(ZRpc rpc, ZNet __instance)
        {
            // A validated peer whose PeerInfo the game took (it has its id and is routed to): sent the network, once.
            if (__instance.IsServer() && RpcHandlers.ValidatedPeers.Contains(rpc) && __instance.GetPeer(rpc) is { } joined && joined.IsReady())
            {
                RoadNetworkSync.Publish();
                PlayerRoadSync.SendPolicyToPeer(joined);
            }
        }
    }

    [HarmonyPatch(typeof(FejdStartup), nameof(FejdStartup.ShowConnectError))]
    public class ShowConnectionError
    {
        private static void Postfix(FejdStartup __instance, ZNet.ConnectionStatus statusOverride)
        {
            var status = statusOverride != ZNet.ConnectionStatus.None ? statusOverride : ZNet.GetConnectionStatus();
            if (__instance.m_connectionFailedPanel.activeSelf && JoinHold.ConnectFailedNote(status) is string note)
            {
                __instance.m_connectionFailedError.fontSizeMax = 25;
                __instance.m_connectionFailedError.fontSizeMin = 15;
                __instance.m_connectionFailedError.text += "\n" + note;
            }
        }
    }

    [HarmonyPatch(typeof(ZNet), nameof(ZNet.Disconnect))]
    public static class RemoveDisconnectedPeerFromVerified
    {
        private static void Prefix(ZNetPeer peer, ref ZNet __instance)
        {
            if (!__instance.IsServer()) return;
            // Remove peer from validated list
            ProceduralRoadsPlugin.ProceduralRoadsLogger.LogInfo(
                $"Peer ({peer.m_rpc.m_socket.GetHostName()}) disconnected, removing from validated list");
            _ = RpcHandlers.ValidatedPeers.Remove(peer.m_rpc);
            RoadNetworkSync.PeerLeft(peer.m_uid);
            PlayerRoadSync.PeerLeft(peer.m_uid);
            _ = RpcHandlers.OtherVersionPeers.Remove(peer.m_rpc);
        }
    }

    public static class RpcHandlers
    {
        public static readonly List<ZRpc> ValidatedPeers = new();
        /// <summary>Peers that answered the version check with another version.</summary>
        internal static readonly Dictionary<ZRpc, string> OtherVersionPeers = new();
        internal static readonly string LocalVersion = ProceduralRoadsPlugin.ModVersion;

        public static void RPC_ProceduralRoads_Version(ZRpc rpc, ZPackage pkg)
        {
            string version = pkg.ReadString();

            ProceduralRoadsPlugin.ProceduralRoadsLogger.LogInfo("Version check, local: " +
                                                                LocalVersion +
                                                                ",  remote: " + version);
            if (!ZNet.instance.IsServer()) JoinHold.ServerVersion(version);
            if (version != LocalVersion)
            {
                if (!ZNet.instance.IsServer()) return;
                ValidatedPeers.Remove(rpc);
                OtherVersionPeers[rpc] = version;
            }
            else
            {
                if (!ZNet.instance.IsServer())
                {
                    // Enable mod on client if versions match
                    ProceduralRoadsPlugin.ProceduralRoadsLogger.LogInfo(
                        "Received same version from server!");
                }
                else
                {
                    // Add client to validated list
                    ProceduralRoadsPlugin.ProceduralRoadsLogger.LogInfo(
                        $"Adding peer ({rpc.m_socket.GetHostName()}) to validated list");
                    OtherVersionPeers.Remove(rpc);
                    if (!ValidatedPeers.Contains(rpc)) ValidatedPeers.Add(rpc);
                }
            }
        }
    }
}