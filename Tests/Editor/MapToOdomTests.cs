using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Unity.Robotics.ROSTCPConnector.ROSGeometry;
using ROS.Publishers;
using ROS.Publishers.GroundTruth;

namespace SmarcAssetsTests
{
    public class MapToOdomTests
    {
        [Test]
        public void Identity()
        {
            var map = new GameObject("map");
            var body = new GameObject("base");
            try
            {
                map.transform.SetPositionAndRotation(new Vector3(10f, 1f, 20f), Quaternion.Euler(0f, 90f, 0f));
                body.transform.SetPositionAndRotation(
                    map.transform.TransformPoint(new Vector3(1f, 0f, 2f)),
                    map.transform.rotation);
                PublishedEdges(map.transform, body.transform,
                    out Vector3 unityToMapT, out Quaternion unityToMapR,
                    out Vector3 odomToBaseT, out Quaternion odomToBaseR,
                    out Vector3 reportedT, out Quaternion reportedR);

                ROSTransformTreePublisher.MapToOdom(
                    unityToMapT, unityToMapR, odomToBaseT, odomToBaseR, reportedT, reportedR,
                    out Vector3 mapToOdomT, out Quaternion mapToOdomR);

                Assert.That(mapToOdomT.magnitude, Is.LessThan(1e-4f));
                Assert.That(Mathf.Abs(Quaternion.Dot(mapToOdomR, Quaternion.identity)), Is.EqualTo(1f).Within(1e-4f));
            }
            finally
            {
                Object.DestroyImmediate(body);
                Object.DestroyImmediate(map);
            }
        }

        [Test]
        public void YawOnBody()
        {
            var map = new GameObject("map");
            var body = new GameObject("base");
            try
            {
                map.transform.SetPositionAndRotation(new Vector3(4f, 0f, -6f), Quaternion.Euler(0f, 90f, 0f));
                body.transform.SetPositionAndRotation(
                    map.transform.TransformPoint(new Vector3(0f, 0f, 100f)),
                    map.transform.rotation);
                PublishedEdges(map.transform, body.transform,
                    out Vector3 unityToMapT, out Quaternion unityToMapR,
                    out Vector3 odomToBaseT, out Quaternion odomToBaseR,
                    out Vector3 reportedT, out Quaternion reportedR);

                var yaw = GT_Odom_Pub.EnuRotation(new Vector3(0f, 0f, 0.05f));
                reportedR = new Quaternion(yaw.x, yaw.y, yaw.z, yaw.w) * reportedR;
                reportedT.x += 2f;

                ROSTransformTreePublisher.MapToOdom(
                    unityToMapT, unityToMapR, odomToBaseT, odomToBaseR, reportedT, reportedR,
                    out Vector3 mapToOdomT, out Quaternion mapToOdomR);

                Vector3 chained = unityToMapR * (mapToOdomR * odomToBaseT + mapToOdomT) + unityToMapT;
                Quaternion chainedR = unityToMapR * mapToOdomR * odomToBaseR;
                Assert.That(Vector3.Distance(chained, reportedT), Is.LessThan(1e-3f));
                Assert.That(Mathf.Abs(Quaternion.Dot(chainedR, reportedR)), Is.EqualTo(1f).Within(1e-4f));
            }
            finally
            {
                Object.DestroyImmediate(body);
                Object.DestroyImmediate(map);
            }
        }

        [Test]
        public void SameTime()
        {
            var robot = new GameObject("sam");
            var link = new GameObject("base_link");
            try
            {
                robot.tag = "robot";
                link.transform.SetParent(robot.transform, false);
                link.transform.position = new Vector3(3f, 1f, 4f);
                link.AddComponent<Rigidbody>();
                var pub = robot.AddComponent<GT_Odom_Pub>();
                pub.topic = "smarc/odom";
                pub.addNoise = true;
                pub.fix = GnssFix.Custom;
                pub.horizontalSigma_m = 0f;
                pub.verticalSigma_m = 0f;
                pub.orientationSigma_rad = 0f;

                Assert.That(pub.EnuPoseAt(10.0, out var first, out _), Is.True);
                link.transform.position += new Vector3(50f, 0f, 0f);
                Assert.That(pub.EnuPoseAt(10.0, out var again, out _), Is.True);
                Assert.That(again.x, Is.EqualTo(first.x).Within(1e-5f));
                Assert.That(again.y, Is.EqualTo(first.y).Within(1e-5f));
                Assert.That(again.z, Is.EqualTo(first.z).Within(1e-5f));

                Assert.That(pub.EnuPoseAt(11.0, out var later, out _), Is.True);
                Assert.That(Mathf.Abs(later.x - first.x), Is.GreaterThan(10f));
            }
            finally
            {
                Object.DestroyImmediate(robot);
            }
        }

        [Test]
        public void BindOdom()
        {
            var robot = new GameObject("sam");
            try
            {
                var truth = Odom(robot, "odom_gt");
                var namespaced = Odom(robot, "/sam/smarc/odom");
                var tree = robot.AddComponent<ROSTransformTreePublisher>();

                tree.BindOdom(robot);
                Assert.That(tree.smarcOdom, Is.SameAs(namespaced));

                tree.smarcOdom = truth;
                tree.BindOdom(robot);
                Assert.That(tree.smarcOdom, Is.SameAs(truth));
            }
            finally
            {
                Object.DestroyImmediate(robot);
            }
        }

        [Test]
        public void TwoOdoms()
        {
            var robot = new GameObject("sam");
            try
            {
                Odom(robot, "smarc/odom");
                Odom(robot, "smarc/odom");
                var tree = robot.AddComponent<ROSTransformTreePublisher>();
                LogAssert.Expect(LogType.Error, new Regex("More than one smarc/odom"));
                tree.BindOdom(robot);
                Assert.That(tree.smarcOdom, Is.Null);
            }
            finally
            {
                Object.DestroyImmediate(robot);
            }
        }

        [Test]
        public void OnlyRelative()
        {
            var robot = new GameObject("sam");
            try
            {
                Odom(robot, "smarc/odom");
                var tree = robot.AddComponent<ROSTransformTreePublisher>();
                tree.OnlyRelative = true;
                tree.BindOdom(robot);
                Assert.That(tree.smarcOdom, Is.Null);
            }
            finally
            {
                Object.DestroyImmediate(robot);
            }
        }

        static void PublishedEdges(
            Transform map, Transform body,
            out Vector3 unityToMapT, out Quaternion unityToMapR,
            out Vector3 odomToBaseT, out Quaternion odomToBaseR,
            out Vector3 reportedT, out Quaternion reportedR)
        {
            var mapT = map.To<ENU>().translation;
            var mapR = map.To<FLU>().rotation;
            unityToMapT = new Vector3((float)mapT.x, (float)mapT.y, (float)mapT.z);
            unityToMapR = new Quaternion((float)mapR.x, (float)mapR.y, (float)mapR.z, (float)mapR.w);
            var local = map.InverseTransformPoint(body.position);
            var localR = Quaternion.Inverse(map.rotation) * body.rotation;
            var odomT = ENU.ConvertFromRUF(local);
            var odomR = ENU.ConvertFromRUF(localR);
            odomToBaseT = new Vector3(odomT.x, odomT.y, odomT.z);
            odomToBaseR = new Quaternion(odomR.x, odomR.y, odomR.z, odomR.w);
            var poseT = body.position.To<ENU>();
            var poseR = body.rotation.To<ENU>();
            reportedT = new Vector3(poseT.x, poseT.y, poseT.z);
            reportedR = new Quaternion(poseR.x, poseR.y, poseR.z, poseR.w);
        }

        static GT_Odom_Pub Odom(GameObject robot, string topic)
        {
            var go = new GameObject(topic);
            go.transform.SetParent(robot.transform, false);
            var pub = go.AddComponent<GT_Odom_Pub>();
            pub.topic = topic;
            return pub;
        }
    }
}
