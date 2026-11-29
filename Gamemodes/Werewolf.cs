using System;
using System.Collections.Generic;
using System.Linq;
using AmongUs.GameOptions;
using Hazel;
using UnityEngine;

namespace EHR.Gamemodes;

internal static class Werewolf
{
    private enum Phase { Preparing, Night, Seer, WolfMeeting, WolfAction, WitchAction, HunterAction, MagicianMeeting, Searching, DayMeeting }
    private enum WwRole { Wolf, RavenWolf, Villager, Seer, Witch, DemonHunter, Magician }
    private enum MeetingKind { None, Wolves, Magician, Day }

    private const CustomGameMode GameMode = CustomGameMode.Werewolf;
    private static readonly Color ModeColor = new Color32(111, 34, 139, byte.MaxValue);
    private static readonly Dictionary<byte, WwRole> Roles = [];
    private static readonly Dictionary<byte, Vector2> NightStartPositions = [];
    private static readonly HashSet<byte> PreparedPlayers = [];
    private static readonly HashSet<byte> DeadTonight = [];
    private static byte WolfTarget = byte.MaxValue;
    private static byte WitchSaveTarget = byte.MaxValue;
    private static bool RavenSecondKillUsed;
    private static int NightNumber;
    private static Phase CurrentPhase;
    private static MeetingKind ActiveMeeting;
    private static readonly HashSet<byte> MeetingVoters = [];
    private static long PhaseEndTS;

    public static bool IsSpecialMeeting => ActiveMeeting is MeetingKind.Wolves or MeetingKind.Magician;

    public static bool ShouldCountMeetingVoter(byte playerId) => !IsSpecialMeeting || MeetingVoters.Contains(playerId);

    private static OptionItem PrepareTime;
    private static OptionItem WolfMeetingTime;
    private static OptionItem WolfActionTime;
    private static OptionItem WolfVision;
    private static OptionItem WolfSpeed;
    private static OptionItem WitchActionTime;
    private static OptionItem WitchVision;
    private static OptionItem WitchSpeed;
    private static OptionItem WitchAntidotes;
    private static OptionItem WitchPoisons;
    private static OptionItem HunterActionTime;
    private static OptionItem HunterVision;
    private static OptionItem HunterSpeed;
    private static OptionItem MagicianActionTime;
    private static OptionItem SearchTime;
    private static OptionItem SearchTimeIncrease;
    private static OptionItem DayMeetingTime;

    public static bool IsEnable => Options.CurrentGameMode == GameMode;

    public static void SetupCustomOption()
    {
        PrepareTime = Seconds(69_230_001, "Werewolf_PrepareTime", 30, true);
        WolfMeetingTime = Seconds(69_230_002, "Werewolf_WolfMeetingTime", 30);
        WolfActionTime = Seconds(69_230_003, "Werewolf_WolfActionTime", 20);
        WolfVision = Multiplier(69_230_004, "Werewolf_WolfVision", 1f);
        WolfSpeed = Multiplier(69_230_005, "Werewolf_WolfSpeed", 1.25f);
        WitchActionTime = Seconds(69_230_006, "Werewolf_WitchActionTime", 20, true);
        WitchVision = Multiplier(69_230_007, "Werewolf_WitchVision", 1f);
        WitchSpeed = Multiplier(69_230_008, "Werewolf_WitchSpeed", 1.25f);
        WitchAntidotes = Count(69_230_009, "Werewolf_WitchAntidotes", 1);
        WitchPoisons = Count(69_230_010, "Werewolf_WitchPoisons", 1);
        HunterActionTime = Seconds(69_230_011, "Werewolf_HunterActionTime", 20, true);
        HunterVision = Multiplier(69_230_012, "Werewolf_HunterVision", 1f);
        HunterSpeed = Multiplier(69_230_013, "Werewolf_HunterSpeed", 1.25f);
        MagicianActionTime = Seconds(69_230_014, "Werewolf_MagicianActionTime", 15, true);
        SearchTime = Seconds(69_230_015, "Werewolf_SearchTime", 20, true);
        SearchTimeIncrease = Seconds(69_230_016, "Werewolf_SearchTimeIncrease", 5);
        DayMeetingTime = Seconds(69_230_017, "Werewolf_DayMeetingTime", 60, true);
    }

    private static OptionItem Seconds(int id, string name, int value, bool header = false) => new IntegerOptionItem(id, name, new(0, 180, 5), value, TabGroup.GameSettings).SetHeader(header).SetGameMode(GameMode).SetValueFormat(OptionFormat.Seconds).SetColor(ModeColor);
    private static OptionItem Count(int id, string name, int value) => new IntegerOptionItem(id, name, new(0, 5, 1), value, TabGroup.GameSettings).SetGameMode(GameMode).SetValueFormat(OptionFormat.Times).SetColor(ModeColor);
    private static OptionItem Multiplier(int id, string name, float value) => new FloatOptionItem(id, name, new(0f, 5f, 0.25f), value, TabGroup.GameSettings).SetGameMode(GameMode).SetValueFormat(OptionFormat.Multiplier).SetColor(ModeColor);

    public static void Init()
    {
        Roles.Clear();
        NightStartPositions.Clear();
        PreparedPlayers.Clear();
        DeadTonight.Clear();
        WolfTarget = WitchSaveTarget = byte.MaxValue;
        RavenSecondKillUsed = false;
        NightNumber = 0;
        CurrentPhase = Phase.Preparing;
        ActiveMeeting = MeetingKind.None;
        MeetingVoters.Clear();
        PhaseEndTS = Utils.TimeStamp + PrepareTime.GetInt();
    }

    public static void OnGameStart()
    {
        if (!AmongUsClient.Instance.AmHost) return;

        AssignRoles();
        foreach ((byte id, WwRole role) in Roles)
        {
            PlayerControl pc = Utils.GetPlayerById(id);
            pc?.RpcChangeRoleBasis(role switch
            {
                WwRole.Wolf or WwRole.RavenWolf or WwRole.DemonHunter => CustomRoles.Impostor,
                WwRole.Witch => CustomRoles.Shapeshifter,
                _ => CustomRoles.Crewmate
            });
            pc?.Notify(GetRoleInfo(role), 30f, true, false);
        }
        Utils.SendMessage(Translator.GetString("Werewolf.ReadyBroadcast"));
    }

    private static void AssignRoles()
    {
        List<PlayerControl> players = Main.EnumeratePlayerControls().Where(x => x.PlayerId < 254).OrderBy(_ => IRandom.Instance.Next(10000)).ToList();
        if (players.Count == 0) return;
        void Set(int index, WwRole role) { if (index < players.Count) Roles[players[index].PlayerId] = role; }
        Set(0, WwRole.RavenWolf); Set(1, WwRole.Wolf); Set(2, WwRole.Seer); Set(3, WwRole.Witch); Set(4, WwRole.DemonHunter); Set(5, WwRole.Magician);
        foreach (PlayerControl pc in players) Roles.TryAdd(pc.PlayerId, WwRole.Villager);
    }

    public static string GetSuffix(PlayerControl seer, PlayerControl target)
    {
        if (!Roles.TryGetValue(seer.PlayerId, out WwRole role)) return string.Empty;
        if (seer.PlayerId == target.PlayerId) return $"<size=80%>{GetRoleInfo(role)}</size>";
        if (IsWolf(role) && Roles.TryGetValue(target.PlayerId, out WwRole tr) && IsWolf(tr)) return $"<size=80%>{Translator.GetString("Werewolf.WolfAlly")}</size>";
        return string.Empty;
    }

    public static bool OnCheckMurder(PlayerControl killer, PlayerControl target)
    {
        if (!AmongUsClient.Instance.AmHost || !killer || !target || !killer.IsAlive() || !target.IsAlive()) return false;
        if (!Roles.TryGetValue(killer.PlayerId, out WwRole role)) return false;
        if (CurrentPhase == Phase.WolfAction && IsWolf(role) && target.PlayerId == WolfTarget) { killer.Kill(target); DeadTonight.Add(target.PlayerId); return false; }
        if (CurrentPhase == Phase.HunterAction && role == WwRole.DemonHunter)
        {
            if (Roles.TryGetValue(target.PlayerId, out WwRole tr) && !IsGood(tr)) { killer.Kill(target); DeadTonight.Add(target.PlayerId); }
            else
            {
                killer.Notify(Translator.GetString("Werewolf.HunterBackfire"));
                killer.Suicide();
            }
            return false;
        }
        killer.Notify(Translator.GetString("Werewolf.InvalidKill"));
        return false;
    }

    public static bool HandleCommand(PlayerControl pc, string text, string[] args)
    {
        if (!AmongUsClient.Instance.AmHost || !IsEnable || !pc || !pc.IsAlive() || !Roles.TryGetValue(pc.PlayerId, out WwRole role))
            return false;

        if (text.StartsWith("/secondkill", StringComparison.OrdinalIgnoreCase)
            && role == WwRole.RavenWolf
            && !RavenSecondKillUsed
            && args.Length > 1
            && byte.TryParse(args[1], out byte targetId))
        {
            PlayerControl target = Utils.GetPlayerById(targetId);
            if (!target || !target.IsAlive() || target.PlayerId == pc.PlayerId) return false;

            // RpcMurderPlayer is suppressed by RpcMurderPlayerPatch; use EHR's host-authoritative kill helper.
            RavenSecondKillUsed = true;
            pc.Kill(target);
            DeadTonight.Add(targetId);
            pc.Notify(Translator.GetString("Werewolf.SecondKillUsed"));
            return true;
        }

        if (text.StartsWith("/changeplace", StringComparison.OrdinalIgnoreCase)
            && role == WwRole.Magician
            && args.Length > 2
            && byte.TryParse(args[1], out byte firstId)
            && byte.TryParse(args[2], out byte secondId)
            && Swap(firstId, secondId))
        {
            pc.Notify(Translator.GetString("Werewolf.ChangePlaceDone"));
            return true;
        }

        return false;
    }

    private static bool Swap(byte firstId, byte secondId)
    {
        if (firstId == secondId) return false;

        PlayerControl first = Utils.GetPlayerById(firstId);
        PlayerControl second = Utils.GetPlayerById(secondId);
        if (!first || !second || !first.IsAlive() || !second.IsAlive()) return false;

        Vector2 firstPosition = first.Pos();
        Vector2 secondPosition = second.Pos();
        first.TP(secondPosition);
        second.TP(firstPosition);
        return true;
    }

    // The host owns the phase clock and starts meetings, matching TheMindGame's
    // PlayerControl.LocalPlayer.NoCheckStartMeeting(null, true) flow.
    public static void FixedUpdate()
    {
        if (!AmongUsClient.Instance.AmHost || !IsEnable || !GameStates.InGame || GameStates.IsEnded)
            return;

        if (ActiveMeeting != MeetingKind.None)
        {
            if (IsSpecialMeeting && MeetingHud.Instance && ShouldEndSpecialMeeting(MeetingHud.Instance))
                MeetingHud.Instance.CheckForEndVoting();

            return;
        }

        if (GameStates.IsMeeting || ExileController.Instance || AntiBlackout.SkipTasks || Utils.TimeStamp < PhaseEndTS)
            return;

        switch (CurrentPhase)
        {
            case Phase.Preparing:
            case Phase.Night:
                StartMeeting(MeetingKind.Wolves);
                break;
            case Phase.WolfAction:
                CurrentPhase = Phase.WitchAction;
                PhaseEndTS = Utils.TimeStamp + WitchActionTime.GetInt();
                break;
            case Phase.WitchAction:
                CurrentPhase = Phase.HunterAction;
                PhaseEndTS = Utils.TimeStamp + HunterActionTime.GetInt();
                break;
            case Phase.HunterAction:
                if (HasAliveRole(WwRole.Magician))
                    StartMeeting(MeetingKind.Magician);
                else
                    StartSearching();
                break;
            case Phase.Searching:
                StartMeeting(MeetingKind.Day);
                break;
        }
    }

    private static bool HasAliveRole(WwRole role)
    {
        return Roles.Any(x => x.Value == role && Utils.GetPlayerById(x.Key)?.IsAlive() == true);
    }

    private static void StartMeeting(MeetingKind kind)
    {
        if (!AmongUsClient.Instance.AmHost || GameStates.IsMeeting || MeetingHud.Instance || !PlayerControl.LocalPlayer)
            return;

        MeetingVoters.Clear();

        IEnumerable<PlayerControl> voters = kind switch
        {
            MeetingKind.Wolves => Main.EnumerateAlivePlayerControls().Where(x => Roles.TryGetValue(x.PlayerId, out WwRole role) && IsWolf(role)),
            MeetingKind.Magician => Main.EnumerateAlivePlayerControls().Where(x => Roles.TryGetValue(x.PlayerId, out WwRole role) && role == WwRole.Magician),
            MeetingKind.Day => Main.EnumerateAlivePlayerControls(),
            _ => Enumerable.Empty<PlayerControl>()
        };

        foreach (PlayerControl voter in voters)
            MeetingVoters.Add(voter.PlayerId);

        if (MeetingVoters.Count == 0)
        {
            if (kind == MeetingKind.Magician) StartSearching();
            else if (kind == MeetingKind.Wolves)
            {
                CurrentPhase = Phase.WolfAction;
                PhaseEndTS = Utils.TimeStamp + WolfActionTime.GetInt();
            }
            else
            {
                CurrentPhase = Phase.Night;
                PhaseEndTS = Utils.TimeStamp + 3;
            }

            return;
        }

        ActiveMeeting = kind;
        CurrentPhase = kind switch
        {
            MeetingKind.Wolves => Phase.WolfMeeting,
            MeetingKind.Magician => Phase.MagicianMeeting,
            _ => Phase.DayMeeting
        };

        // This is intentionally initiated by the host, as in TheMindGame.
        PlayerControl.LocalPlayer.NoCheckStartMeeting(null, true);
    }

    private static bool ShouldEndSpecialMeeting(MeetingHud meetingHud)
    {
        if (!AmongUsClient.Instance.AmHost || !IsSpecialMeeting || !meetingHud)
            return false;

        foreach (byte voterId in MeetingVoters)
        {
            PlayerVoteArea voteArea = meetingHud.playerStates.FirstOrDefault(x => x && x.PlayerId.Value == voterId);
            PlayerControl voter = Utils.GetPlayerById(voterId);

            if (!voteArea || voteArea.AmDead || !voter || !voter.Data || voter.Data.Disconnected || !voter.IsAlive())
                continue;

            if (!voteArea.DidVote)
                return false;
        }

        return true;
    }

    public static void OnMeetingEnded()
    {
        if (!AmongUsClient.Instance.AmHost || ActiveMeeting == MeetingKind.None)
            return;

        MeetingKind endedMeeting = ActiveMeeting;
        ActiveMeeting = MeetingKind.None;
        MeetingVoters.Clear();

        switch (endedMeeting)
        {
            case MeetingKind.Wolves:
                CurrentPhase = Phase.WolfAction;
                PhaseEndTS = Utils.TimeStamp + WolfActionTime.GetInt();
                break;
            case MeetingKind.Magician:
                StartSearching();
                break;
            case MeetingKind.Day:
                NightNumber++;
                CurrentPhase = Phase.Night;
                PhaseEndTS = Utils.TimeStamp + 3;
                break;
        }
    }

    private static void StartSearching()
    {
        CurrentPhase = Phase.Searching;
        PhaseEndTS = Utils.TimeStamp + SearchTime.GetInt() + Math.Max(0, NightNumber) * SearchTimeIncrease.GetInt();
    }

    private static string GetRoleInfo(WwRole role) => Translator.GetString($"Werewolf.RoleInfo.{role}");
    private static bool IsWolf(WwRole role) => role is WwRole.Wolf or WwRole.RavenWolf;
    private static bool IsGood(WwRole role) => role is WwRole.Villager or WwRole.Seer or WwRole.Witch or WwRole.DemonHunter;
}
