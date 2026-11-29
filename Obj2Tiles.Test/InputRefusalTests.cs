using System;
using NUnit.Framework;
using Obj2Tiles.Library;
using Obj2Tiles.Stages;
using Obj2Tiles.Stages.Model;
using Shouldly;

namespace Obj2Tiles.Test;

/// <summary>
/// The refusal of a model that cannot be tiled (exit code 2) against the other failures (exit code 1).
/// </summary>
public class InputRefusalTests
{
    [Test]
    public void InputRefusal_IsFoundInsideTheAggregateExceptionOfAParallelStage()
    {
        // Parallel.ForEach in the splitting and tiling stages wraps the refusal, nested when they are nested.
        var refusal = new InputRefusedException("model.obj line 4: the face uses vertex 9.");
        var wrapped = new AggregateException(new InvalidOperationException("other"),
            new AggregateException(refusal));

        Program.InputRefusal(wrapped).ShouldBeSameAs(refusal);
        Program.InputRefusal(refusal).ShouldBeSameAs(refusal);
    }

    [Test]
    public void InputRefusal_IsNullForEveryOtherFailure()
    {
        Program.InputRefusal(new System.IO.IOException("disk full")).ShouldBeNull();
        Program.InputRefusal(new AggregateException(new InvalidOperationException("other"))).ShouldBeNull();
    }

    private static Tileset Tileset(double childError, double[] childBox) => new()
    {
        GeometricError = 10,
        Root = new TileElement
        {
            GeometricError = 5,
            BoundingVolume = new BoundingVolume { Box = [0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0, 1] },
            Children = [new TileElement { GeometricError = childError, BoundingVolume = new BoundingVolume { Box = childBox } }]
        }
    };

    [Test]
    public void EnsureFinite_AcceptsAFiniteTileset()
    {
        Should.NotThrow(() => StagesFacade.EnsureFinite(Tileset(1, [0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0, 1])));
    }

    // A number that is not finite reaches the tileset only through a fault of Obj2Tiles (the readers refuse the
    // models that gave one), so it fails the run with exit code 1, naming the tile, rather than refusing the model.
    [Test]
    public void EnsureFinite_NamesTheTileWithANumberThatIsNotFinite()
    {
        Should.Throw<InvalidOperationException>(() =>
                StagesFacade.EnsureFinite(Tileset(double.PositiveInfinity, [0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0, 1])))
            .Message.ShouldStartWith("the geometricError of root/children/0 is not a finite number");
        Should.Throw<InvalidOperationException>(() =>
                StagesFacade.EnsureFinite(Tileset(1, [double.NaN, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0, 1])))
            .Message.ShouldStartWith("the bounding volume of root/children/0 is not a finite number");
    }
}
