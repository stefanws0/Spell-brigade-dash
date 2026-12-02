namespace SpellBrigadeDash.Core;

using System;
using System.Globalization;

/// <summary>
/// Co-op: one Blazing Dash flame, as a joined player tells the host (unit-tested, no game types). The game only lets
/// the host really damage enemies, so the host burns enemies in a joined player's fire trail for them.
/// Text form "D1;x;z;radius;life;perTick" (invariant numbers). Values are clamped: a message never makes absurd fire.
/// </summary>
public readonly record struct FlameMessage(float X, float Z, float Radius, float Life, float PerTick)
{
    public const string Protocol = "D1";
    public const float MaxRadius = 10f;
    public const float MaxLife = 10f;
    public const float MaxPerTick = 100000f;

    public string Encode() => string.Create(CultureInfo.InvariantCulture,
        $"{Protocol};{X:0.##};{Z:0.##};{Radius:0.###};{Life:0.##};{PerTick:0.#}");

    public static FlameMessage? Decode(string? text)
    {
        if (string.IsNullOrEmpty(text) || text.Length > 128) return null;
        var p = text.Split(';');
        if (p.Length != 6 || p[0] != Protocol) return null;
        if (!Num(p[1], out var x) || !Num(p[2], out var z) || !Num(p[3], out var r) || !Num(p[4], out var life) || !Num(p[5], out var tick)) return null;
        return new FlameMessage(x, z, Math.Clamp(r, 0f, MaxRadius), Math.Clamp(life, 0f, MaxLife), Math.Clamp(tick, 0f, MaxPerTick));
    }

    private static bool Num(string s, out float v) =>
        float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v) && float.IsFinite(v);
}
