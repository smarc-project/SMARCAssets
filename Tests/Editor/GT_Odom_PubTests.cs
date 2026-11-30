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
        static readonly int[] LinearDiagonal = { 0, 7, 14 };
        static readonly int[] AngularDiagonal = { 21, 28, 35 };

        [Test]
        public void CovarianceDiagonalsAreTheSquaredSigmas()
        {
            var go = new GameObject("odom_pub");
            try
            {
                var pub = go.AddComponent<GT_Odom_Pub>();
                pub.positionSigma_m = 0.5f;
                pub.orientationSigma_rad = 0.1f;
                pub.linearVelocitySigma_mps = 0.2f;
                pub.angularVelocitySigma_radps = 0.04f;

                var odom = new OdometryMsg();
                pub.FillCovarianceDiagonals(odom);

                AssertDiagonal(odom.pose.covariance, 0.25, 0.01);
                AssertDiagonal(odom.twist.covariance, 0.04, 0.0016);
            }
            finally
            {
                Object.DestroyImmediate(go);
            }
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
                AssertDiagonal(odom.pose.covariance, 0.0, 0.0, path);
                AssertDiagonal(odom.twist.covariance, 0.0, 0.0, path);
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

        static void AssertDiagonal(double[] covariance, double linearVariance, double angularVariance, string context = "")
        {
            for (int i = 0; i < 36; i++)
            {
                double expected = System.Array.IndexOf(LinearDiagonal, i) >= 0 ? linearVariance
                    : System.Array.IndexOf(AngularDiagonal, i) >= 0 ? angularVariance
                    : 0.0;
                Assert.That(covariance[i], Is.EqualTo(expected).Within(1e-6), $"{context} covariance[{i}]");
            }
        }
    }
}
