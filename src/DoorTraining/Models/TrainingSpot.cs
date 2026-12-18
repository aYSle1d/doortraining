using System.Numerics;

namespace DoorTraining.Models;

public sealed class Vec3Dto
{
    public float X { get; set; }
    public float Y { get; set; }
    public float Z { get; set; }

    public Vec3Dto() { }

    public Vec3Dto(Vector3 v)
    {
        X = v.X;
        Y = v.Y;
        Z = v.Z;
    }

    public Vector3 ToVector3() => new(X, Y, Z);

    public override string ToString() => $"({X:F0}, {Y:F0}, {Z:F0})";
}

public sealed class TrainingSpot
{
    public string Name { get; set; } = "default";
    public string Description { get; set; } = "";

    /// <summary>2 = Тайный Король (Amber / Rebels), 3 = Архиматерь (Sapphire / Combine).</summary>
    public int Team { get; set; } = 2;

    /// <summary>t1_front | t1_behind | walker_front | walker_cross | base | custom</summary>
    public string Category { get; set; } = "custom";

    /// <summary>True on all non-T1 scenarios (Walkers, Cross-map Walkers, Base) to auto-grant Vortex Web.</summary>
    public bool GrantVortexWeb { get; set; }

    public Vec3Dto PlayerPos { get; set; } = new();
    public Vec3Dto PlayerAngles { get; set; } = new();
    public Vec3Dto TargetPos { get; set; } = new();
    public Vec3Dto? TargetStrafePos { get; set; }

    /// <summary>3D-verified multi-waypoint path for Patrol (route-following) enemy behavior.</summary>
    public List<Vec3Dto> TargetRoute { get; set; } = new();

    public Vec3Dto? ExitZoneCenter { get; set; }
    public float ExitZoneRadius { get; set; } = 450f;

    /// <summary>3D-verified cast position & angles inside the exit zone for Door #1 placement.</summary>
    public Vec3Dto? ExitDoorCastPos { get; set; }
    public Vec3Dto? ExitDoorCastAngles { get; set; }

    public static int GetCategoryOrder(string? category) => (category ?? "").ToLowerInvariant() switch
    {
        "t1_front" => 0,
        "t1_behind" => 1,
        "walker_front" => 2,
        "walker_cross" => 3,
        "base" => 4,
        "patron_spawn" => 5,
        _ => 6
    };
}

public enum TargetMode
{
    Static,
    Strafe,
    Retreat,
    Chase,
    Patrol,
    Random
}
