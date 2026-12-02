using System.Collections;
using NUnit.Framework;
using RosMessageTypes.Geometry;
using RosMessageTypes.Nav;
using RosMessageTypes.Tf2;
using ROS.Publishers;
using ROS.Publishers.GroundTruth;
using Unity.Robotics.ROSTCPConnector;
using UnityEngine;
using UnityEngine.TestTools;

namespace SmarcAssetsTests
{
    public class PlayedChain
    {
        [UnityTest]
        public IEnumerator Chain()
        {
            var robot = new GameObject("sam");
            OdometryMsg odom = null;
            TFMessageMsg tf = null;
            try
            {
                robot.tag = "robot";
                robot.transform.SetPositionAndRotation(new Vector3(10f, 1f, 3f), Quaternion.Euler(0f, 40f, 0f));
                var link = new GameObject("base_link");
                link.transform.SetParent(robot.transform, false);
                link.transform.localPosition = new Vector3(0f, 0f, 8f);
                link.AddComponent<Rigidbody>();

                var pub = robot.AddComponent<GT_Odom_Pub>();
                pub.topic = "smarc/odom";
                pub.addNoise = true;
                pub.fix = GnssFix.Custom;
                pub.horizontalSigma_m = 2f;
                pub.verticalSigma_m = 1f;
                pub.orientationSigma_rad = 0.05f;
                pub.enabled = true;

                var tree = robot.AddComponent<ROSTransformTreePublisher>();
                tree.topic = "/tf";
                tree.enabled = true;

                var ros = ROSConnection.GetOrCreateInstance();
                ros.ConnectOnStart = false;
                ros.Subscribe<OdometryMsg>("/sam/smarc/odom", message => odom = message);
                ros.Subscribe<TFMessageMsg>("/tf", message => tf = message);

                float waited = 0f;
                while (waited < 2f && !SameStamp(odom, tf))
                {
                    waited += Time.deltaTime;
                    yield return null;
                }

                Assert.That(odom, Is.Not.Null, "no smarc/odom");
                Assert.That(tf, Is.Not.Null, "no /tf");
                Assert.That(SameStamp(odom, tf), Is.True, $"stamps {odom.header.stamp.sec}.{odom.header.stamp.nanosec} and {StampOf(tf)}");

                var chained = ChainPose(tf, "sam");
                var poseT = new Vector3((float)odom.pose.pose.position.x, (float)odom.pose.pose.position.y, (float)odom.pose.pose.position.z);
                var poseR = new Quaternion(
                    (float)odom.pose.pose.orientation.x,
                    (float)odom.pose.pose.orientation.y,
                    (float)odom.pose.pose.orientation.z,
                    (float)odom.pose.pose.orientation.w);
                Assert.That(Vector3.Distance(chained.position, poseT), Is.LessThan(1e-3f), Frames(tf));
                Assert.That(Mathf.Abs(Quaternion.Dot(chained.rotation, poseR)), Is.EqualTo(1f).Within(1e-4f));
            }
            finally
            {
                if (robot != null) Object.Destroy(robot);
            }
        }

        static bool SameStamp(OdometryMsg odom, TFMessageMsg tf)
        {
            if (odom == null || tf == null || tf.transforms.Length == 0) return false;
            var stamp = tf.transforms[0].header.stamp;
            return odom.header.stamp.sec == stamp.sec && odom.header.stamp.nanosec == stamp.nanosec;
        }

        static string StampOf(TFMessageMsg tf)
        {
            if (tf == null || tf.transforms.Length == 0) return "none";
            var stamp = tf.transforms[0].header.stamp;
            return $"{stamp.sec}.{stamp.nanosec}";
        }

        static string Frames(TFMessageMsg tf)
        {
            var text = "";
            foreach (var edge in tf.transforms)
                text += $"{edge.header.frame_id}->{edge.child_frame_id} ";
            return text;
        }

        static Pose ChainPose(TFMessageMsg tf, string robot)
        {
            var unityToMap = Edge(tf, "unity_origin", $"{robot}/map");
            var mapToOdom = Edge(tf, $"{robot}/map", $"{robot}/odom");
            var odomToBase = Edge(tf, $"{robot}/odom", $"{robot}/base_link");
            Assert.That(unityToMap, Is.Not.Null);
            Assert.That(mapToOdom, Is.Not.Null);
            Assert.That(odomToBase, Is.Not.Null);
            var rum = Quat(unityToMap.transform.rotation);
            var rmo = Quat(mapToOdom.transform.rotation);
            var rob = Quat(odomToBase.transform.rotation);
            var tum = Vec(unityToMap.transform.translation);
            var tmo = Vec(mapToOdom.transform.translation);
            var tob = Vec(odomToBase.transform.translation);
            return new Pose(rum * (rmo * tob + tmo) + tum, rum * rmo * rob);
        }

        static TransformStampedMsg Edge(TFMessageMsg tf, string parent, string child)
        {
            foreach (var edge in tf.transforms)
            {
                if (edge.header.frame_id == parent && edge.child_frame_id == child) return edge;
            }
            return null;
        }

        static Vector3 Vec(Vector3Msg v) => new Vector3((float)v.x, (float)v.y, (float)v.z);

        static Quaternion Quat(QuaternionMsg q) => new Quaternion((float)q.x, (float)q.y, (float)q.z, (float)q.w);
    }
}
