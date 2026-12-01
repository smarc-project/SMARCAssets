using System.Collections.Generic;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using RosMessageTypes.Nav;
using ROS.Publishers.GroundTruth;

namespace SmarcAssetsTests
{
    public class GT_Odom_PubTests
    {
        static readonly int[] AngularDiagonal = { 21, 28, 35 };

        [Test]
        public void UntickedCovarianceStaysUnknown()
        {
            var go = new GameObject("odom_pub");
            try
            {
                var pub = go.AddComponent<GT_Odom_Pub>();
                pub.reportCovariance = false;
                pub.fix = GnssFix.Gps;

                var odom = new OdometryMsg();
                pub.FillCovarianceDiagonals(odom);

                AssertDiagonal(odom.pose.covariance, 0.0, 0.0, 0.0, 0.0);
            }
            finally
            {
                Object.DestroyImmediate(go);
            }
        }

        [Test]
        public void CustomSigmasAreWrittenWhenTheBoxIsTicked()
        {
            var go = new GameObject("odom_pub");
            try
            {
                var pub = go.AddComponent<GT_Odom_Pub>();
                pub.reportCovariance = true;
                pub.fix = GnssFix.Custom;
                pub.horizontalSigma_m = 0.5f;
                pub.verticalSigma_m = 0.8f;
                pub.orientationSigma_rad = 0.1f;
                pub.linearVelocitySigma_mps = 0.2f;
                pub.angularVelocitySigma_radps = 0.04f;

                var odom = new OdometryMsg();
                pub.FillCovarianceDiagonals(odom);

                AssertDiagonal(odom.pose.covariance, 0.25, 0.25, 0.64, 0.01);
                AssertDiagonal(odom.twist.covariance, 0.04, 0.04, 0.04, 0.0016);
            }
            finally
            {
                Object.DestroyImmediate(go);
            }
        }

        [Test]
        public void AFixPresetOverwritesTheTypedSigmas()
        {
            var go = new GameObject("odom_pub");
            try
            {
                var pub = go.AddComponent<GT_Odom_Pub>();
                pub.reportCovariance = true;
                pub.horizontalSigma_m = 9f;
                pub.fix = GnssFix.RtkFixed;

                var odom = new OdometryMsg();
                pub.FillCovarianceDiagonals(odom);

                Assert.That(odom.pose.covariance[0], Is.EqualTo(0.0004).Within(1e-8));
                Assert.That(odom.pose.covariance[14], Is.EqualTo(0.0009).Within(1e-8));
            }
            finally
            {
                Object.DestroyImmediate(go);
            }
        }

        [Test]
        public void AttitudeNoiseStaysARotationAboutTheEnuAxisItWasGiven()
        {
            var q = GT_Odom_Pub.EnuRotation(new Vector3(0.2f, 0f, 0f));
            Assert.That(q.x, Is.EqualTo(Mathf.Sin(0.1f)).Within(1e-5));
            Assert.That(q.y, Is.EqualTo(0f).Within(1e-6));
            Assert.That(q.z, Is.EqualTo(0f).Within(1e-6));
            Assert.That(q.w, Is.EqualTo(Mathf.Cos(0.1f)).Within(1e-5));
        }

        [Test]
        public void GaussMarkovStepForgetsItselfAndSettlesAtTheSigma()
        {
            // No time has passed, so the error stays. A zero sigma clears it. A real step forgets the old one.
            Assert.That(GT_Odom_Pub.GaussMarkovStep(10f, 2f, 30f, 0f, 0.5f), Is.EqualTo(10f).Within(1e-5));
            Assert.That(GT_Odom_Pub.GaussMarkovStep(10f, 0f, 30f, 1f, 0.5f), Is.EqualTo(0f).Within(1e-5));
            float kept = Mathf.Exp(-1f / 30f);
            float expected = kept * 10f + 2f * Mathf.Sqrt(1f - kept * kept) * 0.5f;
            Assert.That(GT_Odom_Pub.GaussMarkovStep(10f, 2f, 30f, 1f, 0.5f), Is.EqualTo(expected).Within(1e-4));
        }

        [Test]
        public void ShippedSmarcOdomPublishersClaimAnRtkFix()
        {
            // SmarcROSTopics carries smarc/odom for most vehicles; evolo, M350 and FC30 have their own.
            var publishers = ShippedPublishersOn("smarc/odom");
            try
            {
                Assert.That(publishers.Count, Is.GreaterThanOrEqualTo(4));

                foreach (var (path, pub) in publishers)
                {
                    Assert.That(pub.fix, Is.EqualTo(GnssFix.RtkFixed), path);
                    Assert.That(pub.reportCovariance, Is.True, path);
                    Assert.That(pub.addNoise, Is.False, path);
                    var odom = new OdometryMsg();
                    pub.FillCovarianceDiagonals(odom);
                    AssertDiagonal(odom.pose.covariance, 0.0004, 0.0004, 0.0009, 2.5e-5, path);
                    AssertDiagonal(odom.twist.covariance, 0.0009, 0.0009, 0.0009, 2.5e-5, path);
                }
            }
            finally
            {
                DestroyInstances(publishers);
            }
        }

        [Test]
        public void ShippedGroundTruthOdomLeavesTheCovarianceZero()
        {
            // odom_gt is the exact state for debugging and claims no accuracy (FloatsamUSV, BlueROV2_Heavy).
            var publishers = ShippedPublishersOn("odom_gt");
            try
            {
                Assert.That(publishers.Count, Is.GreaterThanOrEqualTo(2));

                foreach (var (path, pub) in publishers)
                {
                    var odom = new OdometryMsg();
                    pub.FillCovarianceDiagonals(odom);
                    AssertDiagonal(odom.pose.covariance, 0.0, 0.0, 0.0, 0.0, path);
                    AssertDiagonal(odom.twist.covariance, 0.0, 0.0, 0.0, 0.0, path);
                }
            }
            finally
            {
                DestroyInstances(publishers);
            }
        }

        static List<(string path, GT_Odom_Pub pub)> ShippedPublishersOn(string topic)
        {
            // A copy, not the asset. FillCovarianceDiagonals writes the sigma fields, and that must not land in the prefab.
            var found = new List<(string path, GT_Odom_Pub pub)>();
            foreach (string guid in AssetDatabase.FindAssets("t:Prefab", new[] { "Packages/com.smarc.assets/Runtime/Prefabs" }))
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                var asset = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                if (asset == null) continue;
                bool publishesTopic = false;
                foreach (var onAsset in asset.GetComponentsInChildren<GT_Odom_Pub>(true))
                {
                    if (onAsset.topic == topic) publishesTopic = true;
                }
                if (!publishesTopic) continue;
                var instance = Object.Instantiate(asset);
                foreach (var pub in instance.GetComponentsInChildren<GT_Odom_Pub>(true))
                {
                    if (pub.topic == topic) found.Add((path, pub));
                }
            }
            return found;
        }

        static void DestroyInstances(List<(string path, GT_Odom_Pub pub)> publishers)
        {
            var roots = new HashSet<GameObject>();
            foreach (var (_, pub) in publishers)
            {
                if (pub != null) roots.Add(pub.transform.root.gameObject);
            }
            foreach (var root in roots) Object.DestroyImmediate(root);
        }

        static void AssertDiagonal(
            double[] covariance, double xVariance, double yVariance, double zVariance, double angularVariance, string context = "")
        {
            for (int i = 0; i < 36; i++)
            {
                double expected = i == 0 ? xVariance
                    : i == 7 ? yVariance
                    : i == 14 ? zVariance
                    : System.Array.IndexOf(AngularDiagonal, i) >= 0 ? angularVariance
                    : 0.0;
                Assert.That(covariance[i], Is.EqualTo(expected).Within(1e-6), $"{context} covariance[{i}]");
            }
        }
    }
}
