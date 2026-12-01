using System.Collections.Generic;
using System.Linq;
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
            // One step with no time keeps a draw of the sigma. A long step forgets the old error.
            Assert.That(GT_Odom_Pub.GaussMarkovStep(10f, 2f, 30f, 0f, 0.5f), Is.EqualTo(1f).Within(1e-5));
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
            Assert.That(publishers.Count, Is.GreaterThanOrEqualTo(4));

            foreach (var (path, pub) in publishers)
            {
                var odom = new OdometryMsg();
                pub.FillCovarianceDiagonals(odom);
                // Horizontal accuracy as a consumer reads it from x and y.
                double hAcc = System.Math.Sqrt(odom.pose.covariance[0] + odom.pose.covariance[7]);
                Assert.That(hAcc, Is.InRange(0.02, 0.1), path);
            }
        }

        [Test]
        public void ShippedGroundTruthOdomLeavesTheCovarianceZero()
        {
            // odom_gt is the exact state for debugging and claims no accuracy (FloatsamUSV, BlueROV2_Heavy).
            var publishers = ShippedPublishersOn("odom_gt");
            Assert.That(publishers.Count, Is.GreaterThanOrEqualTo(2));

            foreach (var (path, pub) in publishers)
            {
                var odom = new OdometryMsg();
                pub.FillCovarianceDiagonals(odom);
                AssertDiagonal(odom.pose.covariance, 0.0, 0.0, 0.0, 0.0, path);
                AssertDiagonal(odom.twist.covariance, 0.0, 0.0, 0.0, 0.0, path);
            }
        }

        static List<(string path, GT_Odom_Pub pub)> ShippedPublishersOn(string topic)
        {
            return AssetDatabase.FindAssets("t:Prefab", new[] { "Packages/com.smarc.assets/Runtime/Prefabs" })
                .Select(AssetDatabase.GUIDToAssetPath)
                .SelectMany(path => AssetDatabase.LoadAssetAtPath<GameObject>(path)
                    .GetComponentsInChildren<GT_Odom_Pub>(true)
                    .Where(pub => pub.topic == topic)
                    .Select(pub => (path, pub)))
                .ToList();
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
