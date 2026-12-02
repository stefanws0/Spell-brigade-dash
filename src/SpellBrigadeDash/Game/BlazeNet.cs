namespace SpellBrigadeDash.Game;

using System;
using System.Collections.Generic;
using Il2CppInterop.Runtime;
using SpellBrigadeDash.Core;
using Unity.Collections;
using Unity.Netcode;
using UnityEngine;
using Object = UnityEngine.Object;

/// <summary>
/// Co-op for Blazing Dash's fire. The game runs spells on every PC but only the host's hits really remove enemy
/// health (a joined player's own hits only predict it), so a joined player's fire trail did no real damage. Now a
/// joined player sends each flame to the host (<see cref="FlameMessage"/>, one Netcode named message), and the host
/// burns the enemies standing in it with that player's stats, through the same <c>Hitbox.Hit</c> the local fire uses.
/// A host without the mod never sees the message. Alone nothing here runs.
/// </summary>
internal static class BlazeNet
{
    public const string MessageName = "SpellBrigadeDash.Flame";
    private const ulong ServerClientId = 0;
    private const float ScanSeconds = 0.1f;
    private const float MaxTargetRadius = 3f;

    private sealed class Remote
    {
        public readonly BlazeTicks Ticks = new(0.5f);
        public float PerTick;
        public int Hits;
    }

    private static CustomMessagingManager.HandleNamedMessageDelegate? _handler; // kept alive for IL2CPP
    private static IntPtr _registeredOn;
    private static readonly Dictionary<ulong, Remote> Remotes = new();
    private static readonly Dictionary<ulong, GameplayPlayerIdentity> Players = new();
    private static float _nextScan;
    private static float _nextPlayers;
    private static bool _client;
    private static int _sent;

    /// <summary>Every frame, with game time.</summary>
    public static void Tick(float now)
    {
        NetworkManager? nm;
        try
        {
            nm = NetworkManager.Singleton;
        }
        catch
        {
            nm = null;
        }

        if (nm == null || !nm.IsListening || nm.CustomMessagingManager == null)
        {
            _registeredOn = IntPtr.Zero;
            _client = false;
            if (Remotes.Count > 0) Remotes.Clear();
            return;
        }

        var cmm = nm.CustomMessagingManager;
        if (_registeredOn != cmm.Pointer)
        {
            Remotes.Clear();
            _handler ??= DelegateSupport.ConvertDelegate<CustomMessagingManager.HandleNamedMessageDelegate>(
                new Action<ulong, FastBufferReader>(OnReceived));
            cmm.RegisterNamedMessageHandler(MessageName, _handler);
            _registeredOn = cmm.Pointer;
            ModLog.Info($"Co-op: Blazing Dash fire sync listening ({(nm.IsServer ? "host" : "client")}).");
        }

        _client = !nm.IsServer;
        if (_client || Remotes.Count == 0 || now < _nextScan) return;
        _nextScan = now + ScanSeconds;
        try
        {
            HostScan(now);
        }
        catch (Exception ex)
        {
            ModLog.ErrorThrottled("blaze-net-scan", ex, Time.unscaledTime);
        }
    }

    /// <summary>The local wizard left a flame. A joined player tells the host; the host and solo players do nothing here.</summary>
    public static void LocalFlame(Vector3 ground, float radius, float life, float perTick)
    {
        if (!_client || !(perTick > 0f)) return;
        try
        {
            var nm = NetworkManager.Singleton;
            if (nm == null || nm.CustomMessagingManager == null) return;
            var payload = new FlameMessage(ground.x, ground.z, radius, life, perTick).Encode();
            var writer = new FastBufferWriter(payload.Length * 2 + 64, Allocator.Temp, -1);
            try
            {
                writer.WriteValueSafe(payload, false);
                nm.CustomMessagingManager.SendNamedMessage(MessageName, ServerClientId, writer, NetworkDelivery.ReliableSequenced);
            }
            finally
            {
                writer.Dispose();
            }

            if (_sent++ == 0) ModLog.Info($"Co-op: sent the first Blazing Dash flame to the host ({payload}).");
        }
        catch (Exception ex)
        {
            ModLog.ErrorThrottled("blaze-net-send", ex, Time.unscaledTime);
        }
    }

    private static void OnReceived(ulong sender, FastBufferReader reader)
    {
        try
        {
            reader.ReadValueSafe(out string payload, false);
            var nm = NetworkManager.Singleton;
            if (nm == null || !nm.IsServer || sender == nm.LocalClientId) return; // only the host burns for others
            var flame = FlameMessage.Decode(payload);
            if (flame == null)
            {
                ModLog.WarnOnce("blaze-net-payload", $"Co-op: ignored a Blazing Dash message this version doesn't understand ('{payload}').");
                return;
            }

            if (!Remotes.TryGetValue(sender, out var r))
            {
                r = new Remote();
                Remotes[sender] = r;
                ModLog.Info($"Co-op: player {sender}'s Blazing Dash fire now burns on the host ({payload}).");
            }

            var f = flame.Value;
            if (r.Ticks.FlameCount >= 400) r.Ticks.Prune(Time.time);
            if (r.Ticks.FlameCount >= 400) return;
            r.PerTick = f.PerTick;
            r.Ticks.AddFlame(f.X, f.Z, f.Radius, Time.time + f.Life);
        }
        catch (Exception ex)
        {
            ModLog.ErrorThrottled("blaze-net-receive", ex, Time.unscaledTime);
        }
    }

    private static void HostScan(float now)
    {
        var any = false;
        foreach (var r in Remotes.Values)
        {
            r.Ticks.Prune(now);
            any |= r.Ticks.FlameCount > 0;
        }

        if (!any) return;
        var enemies = Enemy.AllEnemies;
        if (enemies == null || enemies.Count == 0) return;
        if (now >= _nextPlayers)
        {
            _nextPlayers = now + 1f;
            Players.Clear();
            var found = Object.FindObjectsOfType(Il2CppType.Of<GameplayPlayerIdentity>());
            if (found != null)
            {
                foreach (var obj in found)
                {
                    var identity = obj?.TryCast<GameplayPlayerIdentity>();
                    if (identity != null && identity.stats != null) Players[identity.OwnerClientId] = identity;
                }
            }
        }

        foreach (var (owner, r) in Remotes)
        {
            if (r.Ticks.FlameCount == 0 || !(r.PerTick > 0f)) continue;
            if (!Players.TryGetValue(owner, out var identity) || identity == null || identity.WasCollected) continue;
            var stats = identity.stats;
            if (stats == null) continue;
            var spells = stats.GetEquippedSpells();
            if (spells == null || spells.Count == 0) continue;
            var spell = spells[0];
            for (var i = 0; i < enemies.Count; i++)
            {
                var e = enemies[i];
                if (e == null) continue;
                var pos = e.transform.position;
                if (!r.Ticks.InFlame(pos.x, pos.z, MaxTargetRadius, now)) continue;
                var hb = e.hitbox;
                var health = hb == null ? null : hb.HealthContainer;
                if (hb == null || health == null || health.CurrentHealth <= 0f) continue;
                if (!r.Ticks.InFlame(pos.x, pos.z, 0.5f, now)) continue;
                if (!r.Ticks.TryHit(e.Pointer.ToInt64(), now)) continue;
                var info = new PlayerSpellDamageInfo(owner, spell, new IPlayerStats(stats.Pointer));
                info.Damage = r.PerTick;
                info.Element = ElementType.Fire;
                hb.Hit(info);
                if (r.Hits++ < 3) ModLog.Info($"Co-op: player {owner}'s fire hit an enemy on the host for {r.PerTick:0.#}.");
            }
        }
    }
}
