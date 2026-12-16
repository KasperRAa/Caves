using System.Drawing;
using RoomLibrary;
using RoomLibrary.Enums;
using RoomLibrary.Regulations;
using RoomLibrary.Segmenters;

namespace CaveMap;

public enum RoomKind { Big, Small, Corridor, Impassable }

public class CaveBlueprint : RoomBlueprint
{
    public RoomKind Kind { get; }

    // RoomBlueprint starts with every wall segment closed; only doors are set here.
    // (Setting a wall segment to Wall again would wrongly decrement the library's door count.)
    public CaveBlueprint(RoomKind kind, int width, int height, bool north, bool east, bool south, bool west)
        : base(width, height)
    {
        Kind = kind;
        if (north) for (int i = 0; i < width; i++) SetWall(Direction.North, i, true);
        if (south) for (int i = 0; i < width; i++) SetWall(Direction.South, i, true);
        if (east) for (int i = 0; i < height; i++) SetWall(Direction.East, i, true);
        if (west) for (int i = 0; i < height; i++) SetWall(Direction.West, i, true);
    }

    /// <summary>A square room with one door in the middle, or two spread-out doors, on each of the given sides.</summary>
    public CaveBlueprint(RoomKind kind, int size, int doorsPerSide, params Direction[] doorSides)
        : base(size, size)
    {
        Kind = kind;
        int[] segments = doorsPerSide == 1
            ? [size / 2]
            : [(size - 1) / 3, size - 1 - (size - 1) / 3];
        foreach (var side in doorSides)
            foreach (int segment in segments)
                SetWall(side, segment, true);
    }
}

public class CavePlacement : RoomPlacement<CaveBlueprint>
{
    public CavePlacement(CaveBlueprint blueprint, Point location, Direction rotation)
        : base(blueprint, location, rotation) { }

    public RoomKind Kind => Blueprint.Kind;
}

public class CavePlacementFactory : IPlacementFactory<CaveBlueprint, CavePlacement>
{
    public CavePlacement CreatePlacement(CaveBlueprint blueprint, Point location, Direction rotation) =>
        new(blueprint, location, rotation);
}

public enum SegmenterKind { None, Full, Partial, Star, Dimensions, Area }

public record SegmenterChoice(SegmenterKind Kind, int Threshold, SegmentationType Type)
{
    public static SegmenterChoice Default => new(SegmenterKind.Dimensions, 8, SegmentationType.Partial);

    public Segmenter Create() => Kind switch
    {
        SegmenterKind.None => new NoneSegmenter(),
        SegmenterKind.Full => new FullSegmenter(),
        SegmenterKind.Partial => new PartialSegmenter(),
        SegmenterKind.Star => new StarSegmenter(),
        SegmenterKind.Dimensions => new DimensionsSegmenter(Threshold, Type),
        SegmenterKind.Area => new AreaSegmenter(Threshold, Type),
        _ => throw new ArgumentOutOfRangeException(nameof(Kind)),
    };
}

public record CaveSettings(
    int MapSize,
    int BigRoomSize,
    int SmallRoomCount,
    int SmallRoomSize,
    int ImpassablePercent,
    bool DoorsOnAllSides,
    bool TryAllImpassablePlacements,
    SegmenterChoice Segmenter)
{
    public static CaveSettings Default => new(25, 7, 4, 3, 100, true, true, SegmenterChoice.Default);
}

/// <summary>Stops impassable rooms from being placed once they fill the requested share of the map.</summary>
public class ImpassableCapRule : Rule<CaveBlueprint, CavePlacement, CaveFloor>
{
    public override bool CheckLegality(CavePlacement placement, CaveFloor floor) =>
        floor.ImpassableCount < floor.MaxImpassable;
}

/// <summary>
/// The library has no way to stop a build, so this rule aborts it from the inside: rules are checked for every
/// candidate placement, which lets an abandoned build end long before its next room would be placed.
/// </summary>
public class CancellationRule : Rule<CaveBlueprint, CavePlacement, CaveFloor>
{
    public override bool CheckLegality(CavePlacement placement, CaveFloor floor)
    {
        floor.Cancellation.ThrowIfCancellationRequested();
        return true;
    }
}

public class CaveFloor : Floor<CaveBlueprint, CavePlacement, CaveFloor>
{
    public int MaxImpassable { get; }
    public int ImpassableCount { get; private set; }
    public CancellationToken Cancellation { get; }

    public CaveFloor(CaveSettings settings, CancellationToken cancellation = default)
        : base(settings.MapSize, settings.MapSize, settings.Segmenter.Create(), new CavePlacementFactory(),
               new Settings { TryAllPossiblePlacementsForStandardBlueprints = settings.TryAllImpassablePlacements })
    {
        Cancellation = cancellation;
        var noRules = new Regulation<CaveBlueprint, CavePlacement, CaveFloor>();
        noRules.AddRule(new CancellationRule());
        int s = settings.BigRoomSize, t = settings.SmallRoomSize;

        // Critical rooms must all be placed, in the order they are added.
        // Big rooms get 2 doors per door side, small rooms 1.
        Direction[] allSides = [Direction.North, Direction.East, Direction.South, Direction.West];
        var big = settings.DoorsOnAllSides
            ? new CaveBlueprint(RoomKind.Big, s, 2, allSides)
            : new CaveBlueprint(RoomKind.Big, s, 2, Direction.North, Direction.South);
        var small = settings.DoorsOnAllSides
            ? new CaveBlueprint(RoomKind.Small, t, 1, allSides)
            : new CaveBlueprint(RoomKind.Small, t, 1, Direction.North);
        AddCriticalBlueprint(big, noRules, 1);
        AddCriticalBlueprint(small, noRules, settings.SmallRoomCount);

        // Impassable rooms are standard rooms, so the library's "try all placements" setting applies to them:
        // on, every free cell is tried before falling back to a corridor; off, only one random cell is.
        MaxImpassable = settings.MapSize * settings.MapSize * settings.ImpassablePercent / 100;
        var capped = new Regulation<CaveBlueprint, CavePlacement, CaveFloor>();
        capped.AddRule(new CancellationRule());
        capped.AddRule(new ImpassableCapRule());
        AddStandardBlueprint(new CaveBlueprint(RoomKind.Impassable, 1, 1, false, false, false, false), capped);

        // 1x1 corridors fill the rest; the library requires dead end, hallway, corner, T-cross and cross shapes.
        AddDefaultBlueprint(new CaveBlueprint(RoomKind.Corridor, 1, 1, true, false, false, false));
        AddDefaultBlueprint(new CaveBlueprint(RoomKind.Corridor, 1, 1, true, false, true, false));
        AddDefaultBlueprint(new CaveBlueprint(RoomKind.Corridor, 1, 1, true, true, false, false));
        AddDefaultBlueprint(new CaveBlueprint(RoomKind.Corridor, 1, 1, true, true, true, false));
        AddDefaultBlueprint(new CaveBlueprint(RoomKind.Corridor, 1, 1, true, true, true, true));
    }

    protected override void RoomAdded(CavePlacement placement)
    {
        if (placement.Kind == RoomKind.Impassable) ImpassableCount++;
        // Corridors (default rooms) can't carry rules, so this also covers the corridor-filling stage.
        Cancellation.ThrowIfCancellationRequested();
    }

    /// <summary>Each room once (the library stores a reference per occupied cell).</summary>
    public List<CavePlacement> Rooms => GetAllPlacedRooms().Distinct().ToList();
}
