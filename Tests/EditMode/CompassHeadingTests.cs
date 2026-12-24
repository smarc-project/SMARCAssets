using System.Reflection;
using GeoRef;
using NUnit.Framework;
using UnityEngine;
using Utils = DefaultNamespace.Utils;

public class CompassHeadingTests
{
    GameObject referenceGO;

    [TearDown]
    public void DestroyReference()
    {
        if (referenceGO != null) Object.DestroyImmediate(referenceGO);
    }

    // The default reference point (Askö) with its UTM fields filled the way the inspector does it.
    GlobalReferencePoint MakeReference(UnityCoordinateFrame frame)
    {
        referenceGO = new GameObject("GlobalReferencePoint");
        var reference = referenceGO.AddComponent<GlobalReferencePoint>();
        reference.UnityCoordinateFrame = frame;
        typeof(GlobalReferencePoint)
            .GetMethod("OnValidate", BindingFlags.Instance | BindingFlags.NonPublic)
            .Invoke(reference, null);
        return reference;
    }

    [Test]
    public void PlusZWithNoConvergenceIsZero()
    {
        Assert.AreEqual(0f, Utils.CompassDegrees(new Vector3(0, 0, 1), 0), 1e-4f);
    }

    [Test]
    public void WestWithNoConvergenceIs270()
    {
        Assert.AreEqual(270f, Utils.CompassDegrees(new Vector3(-1, 0, 0), 0), 1e-4f);
    }

    [Test]
    public void PitchDoesNotChangeIt()
    {
        Assert.AreEqual(0f, Utils.CompassDegrees(new Vector3(0, -1, 1), 0), 1e-4f);
    }

    [Test]
    public void JustShortOfNorthWrapsToZero()
    {
        var heading = Utils.CompassDegrees(new Vector3(0, 0, 1), -1e-6f);
        Assert.Less(heading, 360f);
        Assert.AreEqual(0f, heading, 1e-4f);
    }

    [Test]
    public void ConvergenceIsAdded()
    {
        Assert.AreEqual(272.5f, Utils.CompassDegrees(new Vector3(-1, 0, 0), 2.5f), 1e-4f);
        Assert.AreEqual(358f, Utils.CompassDegrees(new Vector3(0, 0, 1), -2f), 1e-4f);
    }

    [Test]
    public void ConvergenceAtAskoReferenceIsAbout2Point22()
    {
        var reference = MakeReference(UnityCoordinateFrame.UTM);
        Assert.AreEqual(33, reference.UTMZone);
        var p = reference.transform.position;
        // WGS84 ellipsoid value from pyproj:
        // Proj(proj='utm', zone=33, ellps='WGS84').get_factors(17.596178, 58.811481).meridian_convergence
        var convergence = reference.GetMeridianConvergenceFromUnityXZ(p.x, p.z);
        Assert.AreEqual(2.221357, convergence, 1e-5);
        Assert.AreEqual(2.2214f, Utils.CompassDegrees(Vector3.forward, (float)convergence), 1e-3f);
    }

    [Test]
    public void CourseIsHeadingWithOnlyVerticalSpeed()
    {
        Assert.AreEqual(270f, Utils.CourseDegrees(new Vector3(0, -0.5f, 0), new Vector3(-1, 0, 0), 0), 1e-4f);
    }

    [Test]
    public void CourseFollowsHorizontalVelocity()
    {
        Assert.AreEqual(90f, Utils.CourseDegrees(new Vector3(1, -5, 0), new Vector3(-1, 0, 0), 0), 1e-4f);
    }

    [Test]
    public void NoReferenceHasNoConvergence()
    {
        Assert.AreEqual(0f, Utils.MeridianConvergenceAt(null, new Vector3(1000, 0, 1000)));
    }

    [Test]
    public void WebMercatorHasNoConvergence()
    {
        var reference = MakeReference(UnityCoordinateFrame.WebMercator);
        var p = reference.transform.position;
        Assert.AreEqual(0.0, reference.GetMeridianConvergenceFromUnityXZ(p.x, p.z));
    }
}
