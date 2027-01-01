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
            // A client's new connection: nothing an earlier server said is shown for this one.
            if (!__instance.IsServer())
            {
                JoinHold.Connecting(peer.m_rpc);
                PeerFormat.OfTheServer = default;
            }
            // Register version check call
            DevBuild.Say("Registering version RPC handler");
            peer.m_rpc.Register($"{ProceduralRoadsPlugin.ModName}_VersionCheck",
                new Action<ZRpc, ZPackage>(RpcHandlers.RPC_ProceduralRoads_Version));
            PlayerRoadSync.RegisterPeerRpcs(peer, __instance.IsServer());

            // Make calls to check versions
            DevBuild.Say("Invoking version check");
            peer.m_rpc.Invoke($"{ProceduralRoadsPlugin.ModName}_VersionCheck", PeerFormat.Say());
        }
    }

    [HarmonyPatch(typeof(ZNet), nameof(ZNet.RPC_PeerInfo))]
    public static class VerifyClient
    {
        private static bool Prefix(ZRpc rpc, ZPackage pkg, ref ZNet __instance)
        {
            if (!__instance.IsServer()) return true;
            // A modded client's version reply is queued before PeerInfo.
            PeerFormat peer = PeerFormat.Of(rpc);
            if (JoinHold.Refuse(rpc, peer)) return false;
            if (!peer.GetsTheNetwork)
                ProceduralRoadsPlugin.ProceduralRoadsLogger.LogInfo($"A peer without {ProceduralRoadsPlugin.ModName} joined: it receives the roads as vanilla terrain");
            return true;
        }

        private static void Postfix(ZRpc rpc, ZNet __instance)
        {
            // A peer that reads the network, whose PeerInfo the game took (it has its id and is routed to): sent the rules for its own roads at
            // once, and the network, once, in the frame it is written by.
            if (__instance.IsServer() && PeerFormat.Of(rpc).GetsTheNetwork && __instance.GetPeer(rpc) is { } joined && joined.IsReady())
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
            PeerFormat.Forget(peer.m_rpc);
            RoadNetworkSync.PeerLeft(peer.m_uid);
            PlayerRoadSync.PeerLeft(peer.m_uid);
        }
    }

    public static class RpcHandlers
    {
        public static void RPC_ProceduralRoads_Version(ZRpc rpc, ZPackage pkg)
        {
            PeerFormat peer = PeerFormat.Read(pkg);
            ProceduralRoadsPlugin.ProceduralRoadsLogger.LogInfo(
                $"Version check, local: {ProceduralRoadsPlugin.ModVersion},  remote: {peer.Version}" + (peer.GetsTheNetwork ? $" (road messages in format {peer.Number})" : ""));
            if (ZNet.instance.IsServer()) PeerFormat.Heard(rpc, peer);
            else
            {
                PeerFormat.OfTheServer = peer;
                JoinHold.ServerVersion(peer.Version!);
            }
        }
    }
}
