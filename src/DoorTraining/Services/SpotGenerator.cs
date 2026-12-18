using System.Numerics;
using DeadworksManaged.Api;
using DoorTraining.Models;

namespace DoorTraining.Services;

public sealed class SpotGenerationReport
{
    public int ObjectivesFound { get; set; }
    public int RoadAnchorsFound { get; set; }
    public int CandidatesTested { get; set; }
    public int SpotsGenerated { get; set; }
    public int AmberSpots { get; set; }
    public int SapphireSpots { get; set; }
    public int CrossWalkerSpots { get; set; }
    public int PatronSpawnSpots { get; set; }
    public int SpotsWithExitDoor { get; set; }
    public List<TrainingSpot> Spots { get; set; } = new();
    public List<string> Notes { get; set; } = new();
}

public static class SpotGenerator
{
    private sealed record ObjectiveInfo(
        string Key,
        string Label,
        int Team,
        string Kind, // "t1" | "walker" | "base"
        Vector3 Position,
        float ExitRadius);

    public static TraceResult TraceWorld(Vector3 start, Vector3 end, bool includePlayerClip = false)
    {
        var mask = InteractionLayer.Solid | InteractionLayer.WorldGeometry;
        if (includePlayerClip) mask |= InteractionLayer.PlayerClip;

        var tr = CGameTrace.Create();
        Trace.SimpleTrace(
            start,
            end,
            RayType_t.Line,
            RnQueryObjectSet.Static,
            mask,
            InteractionLayer.None,
            InteractionLayer.Trigger | InteractionLayer.Player | InteractionLayer.Npc,
            CollisionGroup.Always,
            ref tr);

        return new TraceResult
        {
            HitPosition = start + (end - start) * tr.Fraction,
            Fraction = tr.Fraction,
            DidHit = tr.DidHit,
            Trace = tr
        };
    }

    public static SpotGenerationReport GenerateMidtownSpots()
    {
        var report = new SpotGenerationReport();

        var objectives = CollectObjectives();
        report.ObjectivesFound = objectives.Count;

        var roadAnchors = CollectRoadAnchors();
        report.RoadAnchorsFound = roadAnchors.Count;

        if (objectives.Count == 0 || roadAnchors.Count == 0)
        {
            report.Notes.Add("Map objectives or road anchors not found (verify dl_midtown is loaded).");
            return report;
        }

        foreach (var obj in objectives)
        {
            // Forward toward map center: Team 2 (Amber, Y < 0) -> +Y; Team 3 (Sapphire, Y > 0) -> -Y
            float forwardSign = obj.Team == 2 ? 1f : -1f;
            string factionLabel = obj.Team == 2 ? "Hidden King" : "Archmother";

            // Pre-find a clean flat vertical wall inside this objective's exit zone for Door #1
            var hasExitDoor = TryFindExitDoorCastPoint(obj.Position, out var exitCastPos, out var exitCastAng);

            if (obj.Kind == "t1")
            {
                // 1) Majority: Enemy IN FRONT of tower (real laning! 2 spots per T1)
                int frontCount = GenerateSpotsForObjective(
                    obj, roadAnchors, report,
                    category: "t1_front",
                    grantVortexWeb: false,
                    minDist: 420f, maxDist: 1550f,
                    frontOnly: true, behindOnly: false,
                    forwardSign: forwardSign,
                    maxSpots: 2,
                    suffixBase: "front",
                    descPrefix: $"[{factionLabel}] {obj.Label} (in front of tower)",
                    hasExitDoor ? exitCastPos : null,
                    hasExitDoor ? exitCastAng : null);

                // 2) Optional dive variant: Enemy BEHIND tower (1 spot per T1 where geometry allows)
                GenerateSpotsForObjective(
                    obj, roadAnchors, report,
                    category: "t1_behind",
                    grantVortexWeb: false,
                    minDist: 380f, maxDist: 1150f,
                    frontOnly: false, behindOnly: true,
                    forwardSign: forwardSign,
                    maxSpots: 1,
                    suffixBase: "behind",
                    descPrefix: $"[{factionLabel}] {obj.Label} (behind tower / dive)",
                    hasExitDoor ? exitCastPos : null,
                    hasExitDoor ? exitCastAng : null);

                if (frontCount == 0)
                    report.Notes.Add($"No clear front spot found for {obj.Key}.");
            }
            else if (obj.Kind == "walker")
            {
                // 1) Standard Walker kidnap: Enemy IN FRONT of Walker (+ Vortex Web)
                GenerateSpotsForObjective(
                    obj, roadAnchors, report,
                    category: "walker_front",
                    grantVortexWeb: true,
                    minDist: 480f, maxDist: 1450f,
                    frontOnly: true, behindOnly: false,
                    forwardSign: forwardSign,
                    maxSpots: 1,
                    suffixBase: "front",
                    descPrefix: $"[{factionLabel}] {obj.Label} (in front of Walker + Vortex Web)",
                    hasExitDoor ? exitCastPos : null,
                    hasExitDoor ? exitCastAng : null);

                // 2) Cross-map / long-range Walker kidnaps from other parts of the map (+ Vortex Web ONLY!)
                int crossCount = GenerateSpotsForObjective(
                    obj, roadAnchors, report,
                    category: "walker_cross",
                    grantVortexWeb: true,
                    minDist: 1650f, maxDist: 3200f,
                    frontOnly: true, behindOnly: false,
                    forwardSign: forwardSign,
                    maxSpots: 2,
                    suffixBase: "cross",
                    descPrefix: $"[{factionLabel}] Long-range kidnap to {obj.Label} (+ Vortex Web)",
                    hasExitDoor ? exitCastPos : null,
                    hasExitDoor ? exitCastAng : null);

                report.CrossWalkerSpots += crossCount;
            }
            else if (obj.Kind == "base")
            {
                // Base Guardian kidnap (+ Vortex Web)
                GenerateSpotsForObjective(
                    obj, roadAnchors, report,
                    category: "base",
                    grantVortexWeb: true,
                    minDist: 450f, maxDist: 1400f,
                    frontOnly: true, behindOnly: false,
                    forwardSign: forwardSign,
                    maxSpots: 1,
                    suffixBase: "front",
                    descPrefix: $"[{factionLabel}] {obj.Label} (+ Vortex Web)",
                    hasExitDoor ? exitCastPos : null,
                    hasExitDoor ? exitCastAng : null);
            }
        }

        // Generate Patron -> Spawn (Fountain) kidnap scenarios for both Amber (Team 2) and Sapphire (Team 3)
        GeneratePatronToSpawnSpots(roadAnchors, report);

        // Sort spots in strict progression order: T1 (no web) -> Walkers -> T3 Base -> Patron->Spawn
        report.Spots = report.Spots
            .OrderBy(s => TrainingSpot.GetCategoryOrder(s.Category))
            .ThenBy(s => s.Team)
            .ThenBy(s => s.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        report.SpotsGenerated = report.Spots.Count;
        report.AmberSpots = report.Spots.Count(s => s.Team == 2);
        report.SapphireSpots = report.Spots.Count(s => s.Team == 3);
        report.PatronSpawnSpots = report.Spots.Count(s => s.Category == "patron_spawn");
        report.SpotsWithExitDoor = report.Spots.Count(s => s.ExitDoorCastPos != null);
        return report;
    }

    private static void GeneratePatronToSpawnSpots(List<Vector3> roadAnchors, SpotGenerationReport report)
    {
        var patrons = Entities.ByDesignerName("npc_boss_tier3")
            .Where(e => e.IsValid)
            .Select(e => e.Position)
            .ToList();

        if (patrons.Count == 0) return;

        foreach (var patronPos in patrons)
        {
            int team = patronPos.Y < 0f ? 2 : 3;
            string prefix = team == 2 ? "amber" : "sapphire";
            string factionLabel = team == 2 ? "Hidden King" : "Archmother";
            float sign = team == 2 ? -1f : 1f;

            // Spawn/fountain room sits directly behind each Patron at (patronPos.X, ±10050, ~1220)
            // Keep ring tight (<= 380u) and |Y| <= 10220 so ExitDoorCastPos NEVER lands behind the back wall!
            var spawnCenter = new Vector3(patronPos.X, sign * 10050f, 1220f);
            bool hasExitDoor = TryFindSpawnExitDoorCastPoint(spawnCenter, out var exitCastPos, out var exitCastAng);

            var usedPlayerPositions = new List<Vector3>();
            int generatedPatron = 0;

            // 1) 1 scenario right around the Patron -> Spawn (Fountain)
            for (int ringIdx = 0; ringIdx < 3 && generatedPatron < 1; ringIdx++)
            {
                float ringR = 520f + ringIdx * 240f;
                for (int i = 0; i < 16 && generatedPatron < 1; i++)
                {
                    float rad = i * (MathF.PI * 2f / 16f);
                    var rawPlayer = patronPos + new Vector3(MathF.Cos(rad) * ringR, MathF.Sin(rad) * ringR, 0f);
                    if (MathF.Abs(rawPlayer.Y) > 8550f) continue; // Stay strictly inside Patron arena
                    if (!TrySnapToFloor(rawPlayer, patronPos.Z, out var playerFloor)) continue;
                    if (MathF.Abs(playerFloor.Z - patronPos.Z) > 200f) continue;
                    if (usedPlayerPositions.Any(p => Dist2D(p, playerFloor) < 480f)) continue;
                    if (!IsClearForHero(playerFloor)) continue;

                    var toPatron = Normalize2D(patronPos - playerFloor);
                    TrainingSpot? bestSpot = null;
                    float bestScore = -1f;

                    foreach (float angleDeg in new[] { 0f, -25f, 25f, -50f, 50f })
                    {
                        var dir = Rotate2D(toPatron, angleDeg);
                        foreach (float dist in new[] { 680f, 780f, 580f })
                        {
                            var rawTarget = playerFloor + dir * dist;
                            if (Dist2D(rawTarget, patronPos) > 780f || MathF.Abs(rawTarget.Y) > 8550f) continue;
                            if (!TrySnapToFloor(rawTarget, playerFloor.Z, out var targetFloor)) continue;
                            if (MathF.Abs(targetFloor.Z - playerFloor.Z) > 130f) continue;
                            if (!IsClearForHero(targetFloor)) continue;
                            if (!HasClearLine(playerFloor + new Vector3(0, 0, 48f), targetFloor + new Vector3(0, 0, 48f))) continue;
                            if (!TryFindDoorWall(playerFloor, targetFloor, out var wallPos, out float wallScore)) continue;

                            float score = wallScore + (60f - Dist2D(targetFloor, patronPos) * 0.08f);
                            if (score > bestScore)
                            {
                                bestScore = score;
                                var strafePos = FindSafeStrafePoint(playerFloor, targetFloor);
                                var route = BuildSafePatrolRoute(targetFloor, playerFloor, roadAnchors);
                                var angles = ComputeLookAngles(playerFloor + new Vector3(0, 0, 64f), targetFloor + new Vector3(0, 0, 48f));
                                string spotName = $"{prefix}_patron_spawn_{generatedPatron + 1}";

                                bestSpot = new TrainingSpot
                                {
                                    Name = spotName,
                                    Description = $"[{factionLabel}] Near Patron -> Spawn (fountain) + Vortex Web • dist {dist:F0}u • wall {Dist2D(targetFloor, wallPos):F0}u",
                                    Team = team,
                                    Category = "patron_spawn",
                                    GrantVortexWeb = true,
                                    PlayerPos = new Vec3Dto(playerFloor + new Vector3(0, 0, 4f)),
                                    PlayerAngles = new Vec3Dto(angles),
                                    TargetPos = new Vec3Dto(targetFloor + new Vector3(0, 0, 4f)),
                                    TargetStrafePos = strafePos.HasValue ? new Vec3Dto(strafePos.Value + new Vector3(0, 0, 4f)) : null,
                                    TargetRoute = route,
                                    ExitZoneCenter = new Vec3Dto(spawnCenter),
                                    ExitZoneRadius = 750f,
                                    ExitDoorCastPos = hasExitDoor ? new Vec3Dto(exitCastPos) : null,
                                    ExitDoorCastAngles = hasExitDoor ? new Vec3Dto(exitCastAng) : null
                                };
                            }
                        }
                    }

                    if (bestSpot != null)
                    {
                        report.Spots.Add(bestSpot);
                        usedPlayerPositions.Add(playerFloor);
                        generatedPatron++;
                    }
                }
            }

            // 2) 3 scenarios where enemy roams across the BASE (between T3 and Patron, |Y| = 5800..7500) -> Spawn (Fountain)
            int generatedBaseRoam = 0;
            var baseAnchors = roadAnchors
                .Where(p => p.Y * sign >= 5800f && p.Y * sign <= 7550f && Dist2D(p, patronPos) >= 900f && Dist2D(p, patronPos) <= 2600f)
                .OrderBy(p => Dist2D(p, patronPos))
                .ToList();

            foreach (var rawAnchor in baseAnchors)
            {
                if (generatedBaseRoam >= 3) break;
                if (!TrySnapToFloor(rawAnchor, patronPos.Z, out var playerFloor)) continue;
                if (MathF.Abs(playerFloor.Z - patronPos.Z) > 220f) continue;
                if (usedPlayerPositions.Any(p => Dist2D(p, playerFloor) < 620f)) continue;
                if (!IsClearForHero(playerFloor)) continue;

                // Face outward across the base plaza (toward T3 / side lanes)
                var outward = Normalize2D(playerFloor - patronPos);
                TrainingSpot? bestSpot = null;
                float bestScore = -1f;

                foreach (float angleDeg in new[] { 0f, -35f, 35f, -75f, 75f, 110f, -110f })
                {
                    var dir = Rotate2D(outward, angleDeg);
                    foreach (float dist in new[] { 720f, 840f, 620f })
                    {
                        var rawTarget = playerFloor + dir * dist;
                        if (rawTarget.Y * sign < 5600f || rawTarget.Y * sign > 7650f) continue;
                        if (!TrySnapToFloor(rawTarget, playerFloor.Z, out var targetFloor)) continue;
                        if (MathF.Abs(targetFloor.Z - playerFloor.Z) > 130f) continue;
                        if (!IsClearForHero(targetFloor)) continue;
                        if (!HasClearLine(playerFloor + new Vector3(0, 0, 48f), targetFloor + new Vector3(0, 0, 48f))) continue;
                        if (!TryFindDoorWall(playerFloor, targetFloor, out var wallPos, out float wallScore)) continue;

                        if (wallScore > bestScore)
                        {
                            bestScore = wallScore;
                            var strafePos = FindSafeStrafePoint(playerFloor, targetFloor);
                            var route = BuildSafePatrolRoute(targetFloor, playerFloor, roadAnchors);
                            var angles = ComputeLookAngles(playerFloor + new Vector3(0, 0, 64f), targetFloor + new Vector3(0, 0, 48f));
                            string spotName = $"{prefix}_base_to_spawn_{generatedBaseRoam + 1}";

                            bestSpot = new TrainingSpot
                            {
                                Name = spotName,
                                Description = $"[{factionLabel}] Base roam -> Spawn (fountain) + Vortex Web • dist {dist:F0}u • wall {Dist2D(targetFloor, wallPos):F0}u",
                                Team = team,
                                Category = "patron_spawn",
                                GrantVortexWeb = true,
                                PlayerPos = new Vec3Dto(playerFloor + new Vector3(0, 0, 4f)),
                                PlayerAngles = new Vec3Dto(angles),
                                TargetPos = new Vec3Dto(targetFloor + new Vector3(0, 0, 4f)),
                                TargetStrafePos = strafePos.HasValue ? new Vec3Dto(strafePos.Value + new Vector3(0, 0, 4f)) : null,
                                TargetRoute = route,
                                ExitZoneCenter = new Vec3Dto(spawnCenter),
                                ExitZoneRadius = 750f,
                                ExitDoorCastPos = hasExitDoor ? new Vec3Dto(exitCastPos) : null,
                                ExitDoorCastAngles = hasExitDoor ? new Vec3Dto(exitCastAng) : null
                            };
                        }
                    }
                }

                if (bestSpot != null)
                {
                    report.Spots.Add(bestSpot);
                    usedPlayerPositions.Add(playerFloor);
                    generatedBaseRoam++;
                }
            }
        }
    }

    /// <summary>
    /// Tightly bounded wall finder strictly inside the elevated Spawn/Fountain room (|Y| <= 10220)
    /// so players NEVER spawn outside the back wall of Amber or Sapphire spawn.
    /// </summary>
    private static bool TryFindSpawnExitDoorCastPoint(Vector3 spawnCenter, out Vector3 castPos, out Vector3 castAngles)
    {
        castPos = Vector3.Zero;
        castAngles = Vector3.Zero;
        float bestScore = -1f;

        foreach (float ringDist in new[] { 0f, 120f, 220f, 320f })
        {
            int steps = ringDist == 0f ? 1 : 12;
            for (int i = 0; i < steps; i++)
            {
                float rad = i * (MathF.PI * 2f / steps);
                var raw = spawnCenter + new Vector3(MathF.Cos(rad) * ringDist, MathF.Sin(rad) * ringDist, 0f);
                if (MathF.Abs(raw.Y) > 10220f || MathF.Abs(raw.Y) < 9700f) continue;

                if (!TrySnapToFloor(raw, spawnCenter.Z, out var floor)) continue;
                if (MathF.Abs(floor.Z - spawnCenter.Z) > 90f) continue;
                if (!IsClearForHero(floor)) continue;

                var eye = floor + new Vector3(0, 0, 64f);
                for (int w = 0; w < 16; w++)
                {
                    float wRad = w * (MathF.PI * 2f / 16f);
                    var dir = new Vector3(MathF.Cos(wRad), MathF.Sin(wRad), 0f);
                    var tr = TraceWorld(eye, eye + dir * 420f);
                    if (!tr.DidHit || tr.Trace.StartInSolid) continue;
                    if (MathF.Abs(tr.Trace.HitNormal.Z) > 0.18f) continue;

                    float wallDist = Vector3.Distance(eye, tr.HitPosition);
                    if (wallDist < 110f || wallDist > 380f) continue;

                    var right = new Vector3(-dir.Y, dir.X, 0f);
                    var trUp = TraceWorld(eye + new Vector3(0, 0, 36f), eye + new Vector3(0, 0, 36f) + dir * (wallDist + 24f));
                    var trLeft = TraceWorld(eye - right * 30f, eye - right * 30f + dir * (wallDist + 24f));
                    var trRight = TraceWorld(eye + right * 30f, eye + right * 30f + dir * (wallDist + 24f));
                    if (!trUp.DidHit || !trLeft.DidHit || !trRight.DidHit) continue;
                    if (MathF.Abs(trUp.Trace.HitNormal.Z) > 0.18f) continue;

                    float score = 200f - Dist2D(floor, spawnCenter) * 0.25f - MathF.Abs(wallDist - 220f) * 0.2f;
                    if (score > bestScore)
                    {
                        bestScore = score;
                        castPos = floor + new Vector3(0, 0, 4f);
                        castAngles = ComputeLookAngles(eye, tr.HitPosition);
                    }
                }
            }
        }

        return bestScore > 0f;
    }

    private static int GenerateSpotsForObjective(
        ObjectiveInfo obj,
        List<Vector3> roadAnchors,
        SpotGenerationReport report,
        string category,
        bool grantVortexWeb,
        float minDist,
        float maxDist,
        bool frontOnly,
        bool behindOnly,
        float forwardSign,
        int maxSpots,
        string suffixBase,
        string descPrefix,
        Vector3? exitDoorCastPos,
        Vector3? exitDoorCastAng)
    {
        var usedPlayerPositions = new List<Vector3>();

        var nearbyAnchors = roadAnchors
            .Select(p => (Pos: p, Dist: Dist2D(p, obj.Position), DeltaForward: (p.Y - obj.Position.Y) * forwardSign))
            .Where(x => x.Dist >= minDist && x.Dist <= maxDist)
            .Where(x => !frontOnly || x.DeltaForward > 160f)
            .Where(x => !behindOnly || x.DeltaForward < -160f)
            .OrderBy(x => x.Dist)
            .ToList();

        int generated = 0;

        foreach (var anchor in nearbyAnchors)
        {
            if (generated >= maxSpots) break;
            report.CandidatesTested++;

            if (!TrySnapToFloor(anchor.Pos, obj.Position.Z, out var playerFloor))
                continue;

            // Keep distinct spots spread apart
            if (usedPlayerPositions.Any(p => Dist2D(p, playerFloor) < 520f))
                continue;

            if (!IsClearForHero(playerFloor))
                continue;

            // Determine preferred direction from player to enemy:
            // For "front" scenarios: enemy is FURTHER forward toward map center than player!
            // For "behind" scenarios: enemy is further behind the tower than player.
            var baseDir = frontOnly
                ? Normalize2D(new Vector3((playerFloor.X - obj.Position.X) * 0.35f, forwardSign * 1000f, 0f))
                : Normalize2D(playerFloor - obj.Position);

            if (baseDir == Vector3.Zero) continue;

            TrainingSpot? bestSpot = null;
            float bestScore = -1f;

            foreach (float angleDeg in new[] { 0f, -20f, 20f, -40f, 40f, -65f, 65f })
            {
                var dir = Rotate2D(baseDir, angleDeg);
                // Realistic engagement distances: mostly 680..920u so player has to close gap / time combo
                foreach (float dist in new[] { 760f, 880f, 660f, 980f, 540f })
                {
                    var rawTarget = playerFloor + dir * dist;

                    // Enforce front-of-tower realism: target must be in front of objective (and ahead of player in front mode)
                    if (frontOnly)
                    {
                        float targetAheadOfObj = (rawTarget.Y - obj.Position.Y) * forwardSign;
                        float targetAheadOfPlayer = (rawTarget.Y - playerFloor.Y) * forwardSign;
                        if (targetAheadOfObj < 400f || targetAheadOfPlayer < 120f)
                            continue;
                    }
                    else if (behindOnly)
                    {
                        float targetBehindObj = (rawTarget.Y - obj.Position.Y) * forwardSign;
                        if (targetBehindObj > -120f)
                            continue;
                    }

                    if (!TrySnapToFloor(rawTarget, playerFloor.Z, out var targetFloor))
                        continue;

                    if (MathF.Abs(targetFloor.Z - playerFloor.Z) > 130f)
                        continue;

                    if (!IsClearForHero(targetFloor))
                        continue;

                    if (!HasClearLine(playerFloor + new Vector3(0, 0, 48f), targetFloor + new Vector3(0, 0, 48f)))
                        continue;

                    if (!TryFindDoorWall(playerFloor, targetFloor, out var wallPos, out float wallScore))
                        continue;

                    // Prefer realistic 720-880u distance + nice lane alignment
                    float distBonus = 60f - MathF.Abs(dist - 800f) * 0.15f;
                    float alignBonus = frontOnly ? MathF.Max(0f, (targetFloor.Y - playerFloor.Y) * forwardSign * 0.06f) : 0f;
                    float totalScore = wallScore + alignBonus + distBonus;

                    if (totalScore > bestScore)
                    {
                        bestScore = totalScore;
                        var strafePos = FindSafeStrafePoint(playerFloor, targetFloor);
                        var route = BuildSafePatrolRoute(targetFloor, playerFloor, roadAnchors);
                        var angles = ComputeLookAngles(playerFloor + new Vector3(0, 0, 64f), targetFloor + new Vector3(0, 0, 48f));

                        string idxSuffix = generated == 0 ? "" : $"_{generated + 1}";
                        string spotName = $"{obj.Key}_{suffixBase}{idxSuffix}";
                        float objDist = Dist2D(targetFloor, obj.Position);

                        bestSpot = new TrainingSpot
                        {
                            Name = spotName,
                            Description = $"{descPrefix} • dist {dist:F0}u • obj {objDist:F0}u • wall {Dist2D(targetFloor, wallPos):F0}u",
                            Team = obj.Team,
                            Category = category,
                            GrantVortexWeb = grantVortexWeb,
                            PlayerPos = new Vec3Dto(playerFloor + new Vector3(0, 0, 4f)),
                            PlayerAngles = new Vec3Dto(angles),
                            TargetPos = new Vec3Dto(targetFloor + new Vector3(0, 0, 4f)),
                            TargetStrafePos = strafePos.HasValue ? new Vec3Dto(strafePos.Value + new Vector3(0, 0, 4f)) : null,
                            TargetRoute = route,
                            ExitZoneCenter = new Vec3Dto(obj.Position),
                            ExitZoneRadius = obj.ExitRadius,
                            ExitDoorCastPos = exitDoorCastPos.HasValue ? new Vec3Dto(exitDoorCastPos.Value) : null,
                            ExitDoorCastAngles = exitDoorCastAng.HasValue ? new Vec3Dto(exitDoorCastAng.Value) : null
                        };
                    }
                }
            }

            if (bestSpot != null)
            {
                report.Spots.Add(bestSpot);
                usedPlayerPositions.Add(playerFloor);
                generated++;
            }
        }

        return generated;
    }

    private static List<ObjectiveInfo> CollectObjectives()
    {
        var list = new List<ObjectiveInfo>();
        var seenKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var ent in Entities.All)
        {
            if (!ent.IsValid) continue;
            var dname = ent.DesignerName ?? "";
            var name = ent.Name ?? "";

            // Team 2 — Hidden King (Amber / Rebels)
            if (dname == "npc_trooper_boss" && name.StartsWith("boss_rebel_t1_", StringComparison.OrdinalIgnoreCase))
            {
                string lane = name["boss_rebel_t1_".Length..].ToLowerInvariant();
                string key = $"amber_{lane}_t1";
                if (seenKeys.Add(key))
                    list.Add(new ObjectiveInfo(key, $"T1 Guardian ({lane})", 2, "t1", ent.Position, 460f));
            }
            else if (dname == "npc_boss_tier2" && name.StartsWith("rebels_t2_boss_", StringComparison.OrdinalIgnoreCase))
            {
                string lane = name["rebels_t2_boss_".Length..].ToLowerInvariant();
                string key = $"amber_{lane}_walker";
                if (seenKeys.Add(key))
                    list.Add(new ObjectiveInfo(key, $"T2 Walker ({lane})", 2, "walker", ent.Position, 500f));
            }
            else if (dname == "npc_barrack_boss" && name.StartsWith("rebels_watcher_", StringComparison.OrdinalIgnoreCase))
            {
                string lane = name["rebels_watcher_".Length..].ToLowerInvariant();
                string key = $"amber_{lane}_base";
                if (seenKeys.Add(key))
                    list.Add(new ObjectiveInfo(key, $"Base ({lane})", 2, "base", ent.Position, 520f));
            }
            // Team 3 — Archmother (Sapphire / Combine)
            else if (dname == "npc_trooper_boss" && name.StartsWith("boss_combine_t1_", StringComparison.OrdinalIgnoreCase))
            {
                string lane = name["boss_combine_t1_".Length..].ToLowerInvariant();
                string key = $"sapphire_{lane}_t1";
                if (seenKeys.Add(key))
                    list.Add(new ObjectiveInfo(key, $"T1 Guardian ({lane})", 3, "t1", ent.Position, 460f));
            }
            else if (dname == "npc_boss_tier2" && name.StartsWith("combine_t2_boss_", StringComparison.OrdinalIgnoreCase))
            {
                string lane = name["combine_t2_boss_".Length..].ToLowerInvariant();
                string key = $"sapphire_{lane}_walker";
                if (seenKeys.Add(key))
                    list.Add(new ObjectiveInfo(key, $"T2 Walker ({lane})", 3, "walker", ent.Position, 500f));
            }
            else if (dname == "npc_barrack_boss" && name.StartsWith("combine_watcher_", StringComparison.OrdinalIgnoreCase))
            {
                string lane = name["combine_watcher_".Length..].ToLowerInvariant();
                string key = $"sapphire_{lane}_base";
                if (seenKeys.Add(key))
                    list.Add(new ObjectiveInfo(key, $"Base ({lane})", 3, "base", ent.Position, 520f));
            }
        }

        return list;
    }

    private static List<Vector3> CollectRoadAnchors()
    {
        var anchors = new List<Vector3>();
        foreach (var ent in Entities.All)
        {
            if (!ent.IsValid) continue;
            var dname = ent.DesignerName ?? "";
            if (dname == "citadel_trigger_capture_zipline" ||
                dname == "citadel_zipline_path_node" ||
                dname == "npc_trooper_neutral" ||
                dname == "citadel_breakable_prop")
            {
                anchors.Add(ent.Position);
            }
        }

        // Deduplicate closely packed anchors (~180u grid) so candidate scanning stays fast & diverse
        var deduped = new List<Vector3>();
        var buckets = new HashSet<(int, int)>();
        foreach (var a in anchors)
        {
            var key = ((int)MathF.Floor(a.X / 180f), (int)MathF.Floor(a.Y / 180f));
            if (buckets.Add(key)) deduped.Add(a);
        }
        return deduped;
    }

    /// <summary>
    /// Finds a clean standing spot near the objective facing a wide, flat vertical wall inside the exit zone
    /// so Door #1 can be automatically cast at the start of every round.
    /// </summary>
    private static bool TryFindExitDoorCastPoint(Vector3 objectivePos, out Vector3 castPos, out Vector3 castAngles)
    {
        castPos = Vector3.Zero;
        castAngles = Vector3.Zero;

        float bestScore = -1f;

        foreach (float ringDist in new[] { 200f, 320f, 440f, 560f, 680f, 820f, 960f })
        {
            for (int i = 0; i < 16; i++)
            {
                float rad = i * (MathF.PI * 2f / 16f);
                var raw = objectivePos + new Vector3(MathF.Cos(rad) * ringDist, MathF.Sin(rad) * ringDist, 0f);
                if (!TrySnapToFloor(raw, objectivePos.Z, out var floor)) continue;
                if (MathF.Abs(floor.Z - objectivePos.Z) > 180f) continue;
                if (!IsClearForHero(floor)) continue;

                var eye = floor + new Vector3(0, 0, 64f);
                // Look for a flat vertical wall within 100..520u that is wide enough for a Doorway
                for (int w = 0; w < 16; w++)
                {
                    float wRad = w * (MathF.PI * 2f / 16f);
                    var dir = new Vector3(MathF.Cos(wRad), MathF.Sin(wRad), 0f);
                    var tr = TraceWorld(eye, eye + dir * 520f);
                    if (!tr.DidHit || tr.Trace.StartInSolid) continue;
                    if (MathF.Abs(tr.Trace.HitNormal.Z) > 0.22f) continue;

                    float wallDist = Vector3.Distance(eye, tr.HitPosition);
                    if (wallDist < 100f || wallDist > 500f) continue;

                    // Verify wall is tall & wide enough (Doorway needs clear flat wall surface)
                    var right = new Vector3(-dir.Y, dir.X, 0f);
                    var trUp = TraceWorld(eye + new Vector3(0, 0, 36f), eye + new Vector3(0, 0, 36f) + dir * (wallDist + 28f));
                    var trLeft = TraceWorld(eye - right * 30f, eye - right * 30f + dir * (wallDist + 28f));
                    var trRight = TraceWorld(eye + right * 30f, eye + right * 30f + dir * (wallDist + 28f));
                    if (!trUp.DidHit || !trLeft.DidHit || !trRight.DidHit) continue;
                    if (MathF.Abs(trUp.Trace.HitNormal.Z) > 0.22f) continue;

                    // Check wall hit is reasonably near the objective (wide plazas like amber_purple_walker need up to 1100u)
                    float wallToObj = Dist2D(tr.HitPosition, objectivePos);
                    if (wallToObj > 1100f) continue;

                    // Prefer walls facing inward toward the objective and closer to the tower/walker
                    var wallToObjDir = Normalize2D(objectivePos - tr.HitPosition);
                    float inwardDot = Vector3.Dot(Normalize2D(tr.Trace.HitNormal), wallToObjDir);
                    float score = (inwardDot + 1.0f) * 100f - wallToObj * 0.22f;

                    if (score > bestScore)
                    {
                        bestScore = score;
                        castPos = floor + new Vector3(0, 0, 4f);
                        castAngles = ComputeLookAngles(eye, tr.HitPosition);
                    }
                }
            }
        }

        return bestScore > 0f;
    }

    private static bool TrySnapToFloor(Vector3 rawPos, float referenceZ, out Vector3 floorPos)
    {
        floorPos = Vector3.Zero;
        float startZ = MathF.Min(rawPos.Z, referenceZ + 220f) + 120f;
        var start = new Vector3(rawPos.X, rawPos.Y, startZ);
        var end = new Vector3(rawPos.X, rawPos.Y, referenceZ - 350f);

        var tr = TraceWorld(start, end);
        if (!tr.DidHit || tr.Trace.StartInSolid) return false;
        if (tr.Trace.HitNormal.Z < 0.85f) return false;

        floorPos = tr.HitPosition;
        return true;
    }

    private static bool IsClearForHero(Vector3 floorPos)
    {
        var feet = floorPos + new Vector3(0, 0, 8f);
        var head = floorPos + new Vector3(0, 0, 92f);
        var up = TraceWorld(feet, head, includePlayerClip: true);
        if (up.DidHit || up.Trace.StartInSolid) return false;

        // 16 horizontal rays at 3 heights (ankle/waist/head) with 64u radius + PlayerClip check
        foreach (float zOff in new[] { 18f, 44f, 72f })
        {
            var center = floorPos + new Vector3(0, 0, zOff);
            for (int i = 0; i < 16; i++)
            {
                float rad = i * (MathF.PI / 8f);
                var end = center + new Vector3(MathF.Cos(rad) * 64f, MathF.Sin(rad) * 64f, 0f);
                var tr = TraceWorld(center, end, includePlayerClip: true);
                if (tr.DidHit || tr.Trace.StartInSolid) return false;
            }
        }

        // Cross-box diagonal checks + 4-corner floor continuity checks (prevents spawning inside angled props/ledges)
        foreach (float zOff in new[] { 24f, 56f })
        {
            var d1 = TraceWorld(floorPos + new Vector3(-36f, -36f, zOff), floorPos + new Vector3(36f, 36f, zOff), includePlayerClip: true);
            var d2 = TraceWorld(floorPos + new Vector3(-36f, 36f, zOff), floorPos + new Vector3(36f, -36f, zOff), includePlayerClip: true);
            if (d1.DidHit || d1.Trace.StartInSolid || d2.DidHit || d2.Trace.StartInSolid) return false;
        }

        foreach (var off in new[] { new Vector3(32, 0, 0), new Vector3(-32, 0, 0), new Vector3(0, 32, 0), new Vector3(0, -32, 0) })
        {
            var corner = floorPos + off;
            var down = TraceWorld(corner + new Vector3(0, 0, 48f), corner - new Vector3(0, 0, 48f));
            if (!down.DidHit || down.Trace.StartInSolid || down.Trace.HitNormal.Z < 0.80f) return false;
            if (MathF.Abs(down.HitPosition.Z - floorPos.Z) > 32f) return false;
        }

        return true;
    }

    private static bool HasClearLine(Vector3 a, Vector3 b)
    {
        var tr = TraceWorld(a, b);
        return !tr.DidHit && !tr.Trace.StartInSolid;
    }

    private static bool TryFindDoorWall(Vector3 playerPos, Vector3 targetPos, out Vector3 bestWall, out float bestScore)
    {
        bestWall = Vector3.Zero;
        bestScore = -1f;

        var origin = targetPos + new Vector3(0, 0, 52f);
        var pushDir = Normalize2D(targetPos - playerPos);

        for (int i = 0; i < 16; i++)
        {
            float rad = i * (MathF.PI * 2f / 16f);
            var dir = new Vector3(MathF.Cos(rad), MathF.Sin(rad), 0f);
            var end = origin + dir * 460f;

            var tr = TraceWorld(origin, end);
            if (!tr.DidHit || tr.Trace.StartInSolid) continue;
            if (MathF.Abs(tr.Trace.HitNormal.Z) > 0.25f) continue;

            float wallDist = Vector3.Distance(origin, tr.HitPosition);
            if (wallDist < 100f || wallDist > 440f) continue;

            var highOrigin = origin + new Vector3(0, 0, 42f);
            var highTr = TraceWorld(highOrigin, highOrigin + dir * (wallDist + 24f));
            if (!highTr.DidHit || MathF.Abs(highTr.Trace.HitNormal.Z) > 0.25f) continue;

            float align = Vector3.Dot(dir, pushDir);
            if (align < -0.25f) continue;

            float score = (align + 1.0f) * 100f - MathF.Abs(wallDist - 240f) * 0.25f;
            if (score > bestScore)
            {
                bestScore = score;
                bestWall = tr.HitPosition;
            }
        }

        return bestScore > 0f;
    }

    private static List<Vec3Dto> BuildSafePatrolRoute(Vector3 startFloor, Vector3 playerFloor, List<Vector3> roadAnchors)
    {
        var route = new List<Vec3Dto> { new(startFloor + new Vector3(0, 0, 4f)) };
        var current = startFloor;
        var visited = new List<Vector3> { startFloor };

        // Pick 3 connected walkable waypoints (each 260..620u from previous) along real map paths
        for (int step = 0; step < 3; step++)
        {
            Vector3? bestNext = null;
            float bestScore = float.MinValue;

            foreach (var raw in roadAnchors)
            {
                float d = Dist2D(current, raw);
                if (d < 260f || d > 680f) continue;
                if (visited.Any(v => Dist2D(v, raw) < 240f)) continue;
                // Keep route roughly within combat neighborhood of the spot (< 1400u from player)
                if (Dist2D(playerFloor, raw) > 1450f) continue;

                if (!TrySnapToFloor(raw, current.Z, out var floor)) continue;
                if (MathF.Abs(floor.Z - current.Z) > 95f) continue;
                if (!IsClearForHero(floor)) continue;
                if (!HasClearLine(current + new Vector3(0, 0, 42f), floor + new Vector3(0, 0, 42f))) continue;

                float score = d - MathF.Abs(Dist2D(playerFloor, floor) - 700f) * 0.5f;
                if (score > bestScore)
                {
                    bestScore = score;
                    bestNext = floor;
                }
            }

            if (!bestNext.HasValue) break;
            current = bestNext.Value;
            visited.Add(current);
            route.Add(new Vec3Dto(current + new Vector3(0, 0, 4f)));
        }

        return route;
    }

    private static Vector3? FindSafeStrafePoint(Vector3 playerPos, Vector3 targetPos)
    {
        var forward = Normalize2D(targetPos - playerPos);
        var perp = new Vector3(-forward.Y, forward.X, 0f);

        foreach (float sign in new[] { 1f, -1f })
        {
            foreach (float dist in new[] { 240f, 180f })
            {
                var candidate = targetPos + perp * (dist * sign);
                if (!TrySnapToFloor(candidate, targetPos.Z, out var floor)) continue;
                if (MathF.Abs(floor.Z - targetPos.Z) > 60f) continue;
                if (!IsClearForHero(floor)) continue;
                if (!HasClearLine(targetPos + new Vector3(0, 0, 48f), floor + new Vector3(0, 0, 48f))) continue;
                return floor;
            }
        }

        return null;
    }

    private static Vector3 ComputeLookAngles(Vector3 from, Vector3 to)
    {
        var delta = to - from;
        float horiz = MathF.Sqrt(delta.X * delta.X + delta.Y * delta.Y);
        float yaw = MathF.Atan2(delta.Y, delta.X) * (180f / MathF.PI);
        float pitch = -MathF.Atan2(delta.Z, horiz) * (180f / MathF.PI);
        return new Vector3(pitch, yaw, 0f);
    }

    private static float Dist2D(Vector3 a, Vector3 b) =>
        MathF.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));

    private static Vector3 Normalize2D(Vector3 v)
    {
        var flat = new Vector3(v.X, v.Y, 0f);
        float len = flat.Length();
        return len > 0.001f ? flat / len : Vector3.Zero;
    }

    private static Vector3 Rotate2D(Vector3 v, float degrees)
    {
        float rad = degrees * (MathF.PI / 180f);
        float c = MathF.Cos(rad);
        float s = MathF.Sin(rad);
        return new Vector3(v.X * c - v.Y * s, v.X * s + v.Y * c, 0f);
    }
}
