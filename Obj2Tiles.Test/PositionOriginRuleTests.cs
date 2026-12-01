using System;
using NUnit.Framework;
using Obj2Tiles.Library.Geometry;
using Obj2Tiles.Stages;
using Shouldly;
using SilentWave.Obj2Gltf;

namespace Obj2Tiles.Test;

/// <summary>
/// The origin of the tile positions, per axis: the floor of the centre of the model when the centre is at least
/// 10000 units from the zero point and at least as far as the size of the model, and zero otherwise.
/// </summary>
public class PositionOriginRuleTests
{
    private static PositionOrigin Origin(double minX, double maxX, double minY = -1, double maxY = 1, double minZ = -1, double maxZ = 1) =>
        StagesFacade.ComputePositionOrigin(new Box3(minX, minY, minZ, maxX, maxY, maxZ));

    // The centre of a box that is a point is that point, so these are the thresholds exactly.
    [TestCase(9999.999, 0d)]
    [TestCase(10000d, 10000d)]
    [TestCase(10000.001, 10000d)]
    [TestCase(-9999.999, 0d)]
    [TestCase(-10000d, -10000d)]
    [TestCase(0d, 0d)]
    [TestCase(1200148.56, 1200148d)]
    public void ComputePositionOrigin_CentreAgainstTheDistanceThreshold(double point, double expected)
    {
        Origin(point, point).X.ShouldBe(expected);
    }

    [Test]
    public void ComputePositionOrigin_CentreAtTheThresholdOfASizedModel()
    {
        // Centre 10000, size 20: the centre is on the threshold and far above the size.
        Origin(9990, 10010).X.ShouldBe(10000d);

        // Centre 9999.99, size 20: just below the threshold.
        Origin(9989.99, 10009.99).X.ShouldBe(0d);
    }

    [Test]
    public void ComputePositionOrigin_CentreEqualToTheSize_IsShifted()
    {
        // 10000 to 30000: centre 20000 and size 20000.
        Origin(10000, 30000).X.ShouldBe(20000d);
    }

    [Test]
    public void ComputePositionOrigin_CentreJustBelowTheSize_IsNotShifted()
    {
        // 10000 to 30000.5: centre 20000.25 and size 20000.5. A shift would move a corner away from the zero point.
        Origin(10000, 30000.5).X.ShouldBe(0d);

        // 9999 to 30000: centre 19999.5, size 20001; the centre is above the threshold and below the size.
        Origin(9999, 30000).X.ShouldBe(0d);
    }

    [Test]
    public void ComputePositionOrigin_CentreJustAboveTheSize_IsShifted()
    {
        // 10000 to 29999: centre 19999.5 and size 19999.
        Origin(10000, 29999).X.ShouldBe(19999d);
    }

    // The floor, not a rounding: -25000.25 gives -25001 (a round or a truncation gives -25000), and
    // -25000.5 gives -25001 (a round to even gives -25000).
    [TestCase(-25000.5, -25000.0, -25001d)]
    [TestCase(-25001.0, -25000.0, -25001d)]
    [TestCase(-25000.75, -25000.5, -25001d)]
    [TestCase(-25001.5, -25000.5, -25001d)]
    [TestCase(25000.0, 25001.0, 25000d)]
    [TestCase(25000.5, 25001.5, 25001d)]
    [TestCase(25000.25, 25000.75, 25000d)]
    [TestCase(25000.75, 25001.25, 25001d)]
    public void ComputePositionOrigin_IsTheFloorOfTheCentre(double min, double max, double expected)
    {
        var origin = Origin(min, max);

        origin.X.ShouldBe(expected);
        origin.X.ShouldBe(Math.Floor((min + max) / 2));
    }

    [Test]
    public void ComputePositionOrigin_NegativeCentre_FloorsTowardsNegativeInfinity()
    {
        // Centre -25000.25: the floor is -25001, what a round or a truncation does not give.
        Origin(-25000.5, -25000.0).X.ShouldBe(-25001d);
    }

    [Test]
    public void ComputePositionOrigin_EachAxisIsDecidedOnItsOwn()
    {
        // X far from the zero point, Y just below the threshold, Z far and negative.
        var origin = StagesFacade.ComputePositionOrigin(
            new Box3(1200133.06, 9999.0, -5480380.5, 1200163.06, 9999.998, -5480370.5));

        origin.X.ShouldBe(1200148d);
        origin.Y.ShouldBe(0d);
        origin.Z.ShouldBe(-5480376d);

        // And the other way round: only Y is far.
        var onlyY = StagesFacade.ComputePositionOrigin(new Box3(-5, 8179735.03, 40, 5, 8179765.03, 50));

        onlyY.X.ShouldBe(0d);
        onlyY.Y.ShouldBe(8179750d);
        onlyY.Z.ShouldBe(0d);
        onlyY.IsZero.ShouldBeFalse();
    }

    [Test]
    public void ComputePositionOrigin_ASizeThatNoCentreMatches_IsZeroOnThatAxisOnly()
    {
        // X: a stray face at the zero point makes the model as large as its centre. Y is a plain projected axis.
        var origin = StagesFacade.ComputePositionOrigin(new Box3(0, 8179735, 0, 20000, 8179765, 1));

        origin.X.ShouldBe(0d);
        origin.Y.ShouldBe(8179750d);
    }

    [TestCase(-50000d, 50000d)]
    [TestCase(-0.5, 0.5)]
    [TestCase(0d, 0d)]
    public void ComputePositionOrigin_CentreZero_IsZero(double min, double max)
    {
        Origin(min, max).IsZero.ShouldBeTrue();
    }

    [Test]
    public void ComputePositionOrigin_LargeSize()
    {
        // 1e9 to 3e9: centre 2e9 equals the size 2e9.
        Origin(1e9, 3e9).X.ShouldBe(2e9);

        // 1e6 to 1e9: the centre 5.005e8 is below the size 9.99e8.
        Origin(1e6, 1e9).X.ShouldBe(0d);

        // A model of 1e300 units does not overflow the size.
        Origin(1e300, 3e300).X.ShouldBe(Math.Floor(2e300));
    }

    [Test]
    public void ComputePositionOrigin_EmptyBounds_IsZero()
    {
        // What the union of no tile gives: the minimum above the maximum.
        var empty = new Box3(double.MaxValue, double.MaxValue, double.MaxValue, double.MinValue, double.MinValue, double.MinValue);

        StagesFacade.ComputePositionOrigin(empty).IsZero.ShouldBeTrue();
    }

    [TestCase(double.NaN, 1e6)]
    [TestCase(1e6, double.NaN)]
    [TestCase(double.NegativeInfinity, 1e6)]
    [TestCase(1e6, double.PositiveInfinity)]
    [TestCase(double.NegativeInfinity, double.PositiveInfinity)]
    public void ComputePositionOrigin_NotFiniteBounds_IsZero(double min, double max)
    {
        StagesFacade.ComputePositionOrigin(new Box3(min, 8179735, 0, max, 8179765, 1)).X.ShouldBe(0d);
    }

    [Test]
    public void ComputePositionOrigin_ResultIsAWholeNumber()
    {
        var origin = StagesFacade.ComputePositionOrigin(new Box3(1200133.06, 8179735.03, 40.5, 1200164.06, 8179766.03, 50));

        origin.X.ShouldBe(Math.Floor(origin.X));
        origin.Y.ShouldBe(Math.Floor(origin.Y));
        origin.Z.ShouldBe(Math.Floor(origin.Z));
    }
}
