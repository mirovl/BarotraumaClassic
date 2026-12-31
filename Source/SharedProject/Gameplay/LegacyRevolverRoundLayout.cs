using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using Barotrauma;
using Barotrauma.Networking;
using BarotraumaLegacyRestoration.Configuration;
using BarotraumaLegacyRestoration.Core;
using HarmonyLib;

namespace BarotraumaLegacyRestoration.Gameplay;

internal static class LegacyRevolverRoundLayout
{
    private sealed class Layout { public bool SixChambers; }
    private static readonly ConditionalWeakTable<NetworkMember, Layout> NetworkLayouts = new();
    private static readonly ConditionalWeakTable<GameSession, Layout> LocalLayouts = new();
    private const int ModernMarker = 0x2a;
    private const int LegacyMarker = 0x2b;

    internal static string? BindingIssue { get; set; } = "STARTGAME layout transport is unverified.";
    internal static string? CapabilityBindingIssue { get; private set; } = "Character-info capability transport is unverified.";
    private const int CapabilityMarker = 0x16;

    internal static void WriteCapability(IWriteMessage message, bool supported)
    {
        if (supported && message.BitPosition % 8 == 5)
        {
            message.WriteRangedInteger(CapabilityMarker & 7, 0, 7);
        }
        else if (supported && message.BitPosition % 8 == 3)
        {
            message.WriteRangedInteger(CapabilityMarker, 0, 31);
        }
        message.WritePadBits();
    }

    internal static bool ReadCapability(IReadMessage message)
    {
        bool supported = (message.BitPosition % 8) switch
        {
            5 => message.ReadRangedInteger(0, 7) == (CapabilityMarker & 7),
            3 => message.ReadRangedInteger(0, 31) == CapabilityMarker,
            _ => false
        };
        message.ReadPadBits();
        return supported;
    }

    internal static IEnumerable<CodeInstruction> ReplaceCapabilityPadding(IEnumerable<CodeInstruction> instructions,
        MethodInfo padding, MethodInfo replacement, bool addSender)
    {
        List<CodeInstruction> body = instructions.ToList();
        var matches = body.Where(i => i.Calls(padding)).ToArray();
        if (matches.Length != 1)
        {
            const string issue = "Expected one character-info padding call for revolver capability.";
            CapabilityBindingIssue = issue;
            LegacyLogger.Warning(issue);
            return body;
        }

        CodeInstruction call = matches[0];
        if (addSender)
        {
            var sender = new CodeInstruction(OpCodes.Ldarg_2);
            sender.labels.AddRange(call.labels);
            sender.blocks.AddRange(call.blocks);
            call.labels.Clear();
            call.blocks.Clear();
            body.Insert(body.IndexOf(call), sender);
        }
        call.opcode = OpCodes.Call;
        call.operand = replacement;
        CapabilityBindingIssue = null;
        return body;
    }

    internal static bool UseSixChambers
    {
        get
        {
            if (GameMain.NetworkMember is { } member)
            {
#if CLIENT
                if (!member.GameStarted) { return false; }
#endif
                return BindingIssue == null && NetworkLayouts.TryGetValue(member, out var layout) &&
                    layout.SixChambers;
            }

            return GameMain.GameSession is { } session && LocalLayouts.TryGetValue(session, out var local)
                ? local.SixChambers : LegacyConfig.LegacyGameplay;
        }
    }

    internal static void BeginLocalRound(GameSession session)
    {
        if (GameMain.NetworkMember == null)
        {
            LocalLayouts.GetOrCreateValue(session).SixChambers = LegacyConfig.LegacyGameplay;
        }
    }

    internal static void SetNetworkLayout(NetworkMember member, bool sixChambers) =>
        NetworkLayouts.GetOrCreateValue(member).SixChambers = sixChambers;

    internal static void ClearNetworkLayout(NetworkMember member) => NetworkLayouts.Remove(member);

    // STARTGAME 1.15.38.1 has two meaningful bits in its final header byte.
    // Vanilla skips the remaining six bits immediately before reading monster settings.
    internal static void WriteLayout(IWriteMessage message, bool sixChambers)
    {
        if (message.BitPosition % 8 == 2)
        {
            message.WriteRangedInteger(sixChambers ? LegacyMarker : ModernMarker, 0, 63);
        }
        message.WritePadBits();
    }

    internal static bool ReadLayout(IReadMessage message)
    {
        bool sixChambers = message.BitPosition % 8 == 2 &&
            message.ReadRangedInteger(0, 63) == LegacyMarker;
        message.ReadPadBits();
        return sixChambers;
    }

    internal static IEnumerable<CodeInstruction> ReplaceHeaderPadding(IEnumerable<CodeInstruction> instructions,
        MethodInfo? padding, MethodInfo? monsterSettings, MethodInfo? replacement)
    {
        List<CodeInstruction> body = instructions.ToList();
        int[] monsterCalls = monsterSettings == null ? Array.Empty<int>() :
            Enumerable.Range(0, body.Count).Where(i => body[i].Calls(monsterSettings)).ToArray();
        int[] paddingCalls = padding != null && monsterCalls.Length == 1
            ? Enumerable.Range(0, monsterCalls[0]).Where(i => body[i].Calls(padding)).ToArray()
            : Array.Empty<int>();
        if (paddingCalls.Length != 1 || replacement == null)
        {
            const string issue = "STARTGAME header padding or monster-settings boundary did not match.";
            BindingIssue = issue;
            LegacyLogger.Warning(issue);
            return body;
        }

        CodeInstruction call = body[paddingCalls[0]];
        call.opcode = OpCodes.Call;
        call.operand = replacement;
        BindingIssue = null;
        return body;
    }
}

[HarmonyPatch(typeof(GameSession), nameof(GameSession.StartRound), typeof(LevelData), typeof(bool))]
internal static class LegacyRevolverLocalRoundPatch
{
    private static void Prefix(GameSession __instance) => LegacyRevolverRoundLayout.BeginLocalRound(__instance);
}

#if SERVER
[HarmonyPatch(typeof(GameServer), "UpdateCharacterInfo", typeof(IReadMessage), typeof(Client))]
internal static class LegacyRevolverServerCapabilityPatch
{
    private static readonly ConditionalWeakTable<Client, object> CapableClients = new();
    internal static bool SupportsLayout(Client client) => CapableClients.TryGetValue(client, out _);

    private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) =>
        LegacyRevolverRoundLayout.ReplaceCapabilityPadding(instructions,
            AccessTools.Method(typeof(IReadMessage), nameof(IReadMessage.ReadPadBits)),
            AccessTools.Method(typeof(LegacyRevolverServerCapabilityPatch), nameof(ReadCapability)), addSender: true);

    private static void ReadCapability(IReadMessage message, Client sender)
    {
        if (LegacyRevolverRoundLayout.ReadCapability(message))
        {
            CapableClients.GetValue(sender, static _ => new object());
        }
    }
}

[HarmonyPatch(typeof(GameServer), "StartGame")]
internal static class LegacyRevolverServerRoundStartPatch
{
    private static void Prefix(GameServer __instance) => LegacyRevolverRoundLayout.SetNetworkLayout(__instance,
        LegacyConfig.LegacyGameplay && LegacyRevolverReloadHelper.CompatibilityIssue == null &&
        LegacyRevolverRoundLayout.CapabilityBindingIssue == null &&
        __instance.ConnectedClients.All(LegacyRevolverServerCapabilityPatch.SupportsLayout));
}

[HarmonyPatch(typeof(GameServer), nameof(GameServer.EndGame))]
internal static class LegacyRevolverServerRoundEndPatch
{
    private static void Postfix(GameServer __instance) => LegacyRevolverRoundLayout.ClearNetworkLayout(__instance);
}

[HarmonyPatch(typeof(GameServer), "SendStartMessage", typeof(int), typeof(string), typeof(GameSession), typeof(Client), typeof(bool))]
internal static class LegacyRevolverServerStartMessagePatch
{
    private static bool Prefix(GameServer __instance, Client client, bool includesFinalize)
    {
        if (!LegacyRevolverRoundLayout.UseSixChambers || LegacyRevolverServerCapabilityPatch.SupportsLayout(client))
        {
            return true;
        }

        // Initial sends enumerate the live client list. Disconnect only from the
        // individual response path, after a client replied without the capability.
        if (includesFinalize)
        {
            __instance.DisconnectClient(client, PeerDisconnectPacket.Custom(
                ClassicText.Get("notice.revolver", "This Barotrauma Classic round uses the six-chamber revolver. Update and approve the matching client plugin before joining.")));
        }
        return false;
    }

    private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) =>
        LegacyRevolverRoundLayout.ReplaceHeaderPadding(instructions,
            AccessTools.Method(typeof(IWriteMessage), nameof(IWriteMessage.WritePadBits)),
            AccessTools.Method(typeof(ServerSettings), "WriteMonsterEnabled", new[] { typeof(IWriteMessage), typeof(Dictionary<Identifier, bool>) }),
            AccessTools.Method(typeof(LegacyRevolverServerStartMessagePatch), nameof(WriteRoundLayout)));

    private static void WriteRoundLayout(IWriteMessage message) =>
        LegacyRevolverRoundLayout.WriteLayout(message, LegacyRevolverRoundLayout.UseSixChambers);
}
#else
[HarmonyPatch(typeof(GameClient), nameof(GameClient.WriteCharacterInfo), typeof(IWriteMessage), typeof(string), typeof(bool))]
internal static class LegacyRevolverClientCapabilityPatch
{
    private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) =>
        LegacyRevolverRoundLayout.ReplaceCapabilityPadding(instructions,
            AccessTools.Method(typeof(IWriteMessage), nameof(IWriteMessage.WritePadBits)),
            AccessTools.Method(typeof(LegacyRevolverClientCapabilityPatch), nameof(WriteCapability)), addSender: false);

    private static void WriteCapability(IWriteMessage message) =>
        LegacyRevolverRoundLayout.WriteCapability(message, LegacyRevolverRoundLayout.BindingIssue == null &&
            LegacyRevolverReloadHelper.CompatibilityIssue == null);
}

[HarmonyPatch(typeof(GameClient), "StartGame", typeof(IReadMessage))]
internal static class LegacyRevolverClientRoundStartPatch
{
    private static void Prefix(GameClient __instance) => LegacyRevolverRoundLayout.ClearNetworkLayout(__instance);
}

[HarmonyPatch(typeof(GameClient), "StartGame", typeof(IReadMessage))]
[HarmonyPatch(MethodType.Enumerator)]
internal static class LegacyRevolverClientStartMessagePatch
{
    private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) =>
        LegacyRevolverRoundLayout.ReplaceHeaderPadding(instructions,
            AccessTools.Method(typeof(IReadMessage), nameof(IReadMessage.ReadPadBits)),
            AccessTools.Method(typeof(ServerSettings), "ReadMonsterEnabled", new[] { typeof(IReadMessage) }),
            AccessTools.Method(typeof(LegacyRevolverClientStartMessagePatch), nameof(ReadRoundLayout)));

    private static void ReadRoundLayout(IReadMessage message)
    {
        bool sixChambers = LegacyRevolverRoundLayout.ReadLayout(message);
        if (GameMain.Client is { } client)
        {
            LegacyRevolverRoundLayout.SetNetworkLayout(client, sixChambers);
        }
    }
}
#endif
