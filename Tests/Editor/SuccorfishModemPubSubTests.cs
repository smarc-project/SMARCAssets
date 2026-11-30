using System;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Unity.Robotics.UrdfImporter;
using ROS;
using ROS.Core;
using VehicleComponents;
using VehicleComponents.Acoustics;

namespace SmarcAssetsTests
{
    // Topic wiring, the service registration and the transceiver hookup need ROS and play mode;
    // they are exercised by the sim run with the serial_ping_pkg nodes.
    public class SuccorfishModemPubSubTests
    {
        const string PrefabDir = "Packages/com.smarc.assets/Runtime/Prefabs/";

        [Test]
        public void BinaryDataFramesAreBytesOnly()
        {
            var binary = AsciiBytes.Concat(AsciiBytes.FromString("#B00703"), new byte[] { 0x7D, 0x0A, 0xFF });
            Assert.That(SuccorfishModem_PubSub.PrintableLine(binary), Is.Null);
            Assert.That(SuccorfishModem_PubSub.PrintableLine(AsciiBytes.FromString("#B00705Hello")), Is.EqualTo("#B00705Hello"));
            Assert.That(SuccorfishModem_PubSub.PrintableLine(AsciiBytes.FromString(" #Y,OK,007,R ")), Is.EqualTo("#Y,OK,007,R"));
            Assert.That(SuccorfishModem_PubSub.PrintableLine(AsciiBytes.FromString("  ")), Is.Null);
        }

        [Test]
        public void ReplyAnswersOnTheFirstMatchingLine()
        {
            var reply = new SuccorfishModem_PubSub.PendingReply(@"^#Y,OK,007", 15.0);
            reply.StartAt(0.5);
            reply.SeeFrame("#A007");
            Assert.That(reply.Response.IsCompleted, Is.False);
            reply.SeeFrame("#Y,OK,007,R");
            reply.SeeFrame("#I1");

            var response = reply.Response.Result;
            Assert.That(response.success, Is.True);
            Assert.That(response.matched_line, Is.EqualTo("#Y,OK,007,R"));
            Assert.That(response.lines, Is.EqualTo(new[] { "#A007", "#Y,OK,007,R" }));
            Assert.That(response.message, Is.EqualTo("matched"));
        }

        [Test]
        public void ReplyTimesOutOnSimTime()
        {
            var reply = new SuccorfishModem_PubSub.PendingReply("#R002", 2.0);
            reply.StartAt(10.0);
            reply.SeeFrame("$P002");
            reply.ExpireAt(11.9);
            Assert.That(reply.Response.IsCompleted, Is.False);
            reply.ExpireAt(12.0);

            var response = reply.Response.Result;
            Assert.That(response.success, Is.False);
            Assert.That(response.matched_line, Is.EqualTo(""));
            Assert.That(response.lines, Is.EqualTo(new[] { "$P002" }));
            Assert.That(response.message, Is.EqualTo("timeout: no matching reply"));
        }

        [Test]
        public void NoRegexCollectsUntilTheDeadline()
        {
            var reply = new SuccorfishModem_PubSub.PendingReply("", 5.0);
            reply.StartAt(0.0);
            reply.SeeFrame("#PAYLOADTTL,1");
            reply.ExpireAt(5.0);
            reply.SeeFrame("late");

            var response = reply.Response.Result;
            Assert.That(response.success, Is.True);
            Assert.That(response.lines, Is.EqualTo(new[] { "#PAYLOADTTL,1" }));
            Assert.That(response.message, Is.EqualTo("collected 1 line(s)"));
        }

        [TestCase("lolo_auv_v1.prefab", true)]
        [TestCase("FloatsamUSV.prefab", true)]
        [TestCase("sam_auv_v1.prefab", false)]
        [TestCase("Components/SAMActuators.prefab", false)]
        public void VehiclePrefabsCarryAnActiveModem(string prefab, bool teensyFrontEnd)
        {
            var root = AssetDatabase.LoadAssetAtPath<GameObject>(PrefabDir + prefab);
            Assert.That(root, Is.Not.Null);
            var acoustic = root.GetComponentsInChildren<Transform>(true).Single(t => t.name == "AcousticTransceiver").gameObject;

            Assert.That(acoustic.activeSelf, Is.True);
            Assert.That(GameObjectUtility.GetMonoBehavioursWithMissingScriptCount(acoustic), Is.EqualTo(0));
            Assert.That(acoustic.GetComponent<Transceiver>(), Is.Not.Null);
            Assert.That(acoustic.GetComponent<SuccorfishModem_PubSub>().TeensyFrontEnd, Is.EqualTo(teensyFrontEnd));
        }

        [Test]
        public void FramesQueuedBeforeTheWriteAreNotItsReply()
        {
            // A binary #B (no rx text) and an old #I were waiting when $B05Hello was written.
            var reply = new SuccorfishModem_PubSub.PendingReply(@"^\$B", 2.0);
            reply.IgnoreFramesAlreadyQueued(2);
            reply.StartAt(1.0);
            reply.SeeFrame(null);
            reply.SeeFrame("#I123");
            reply.SeeFrame("$B05");

            Assert.That(reply.Response.Result.matched_line, Is.EqualTo("$B05"));
            Assert.That(reply.Response.Result.lines, Is.EqualTo(new[] { "$B05" }));
        }

        [Test]
        public void NothingToWaitForAnswersWrittenOnTheWrite()
        {
            var reply = new SuccorfishModem_PubSub.PendingReply("", 0.0);
            Assert.That(reply.Waits, Is.False);
            Assert.That(reply.Response.IsCompleted, Is.False, "not before the write: it may still be queued behind another reply");
            reply.StartAt(3.0);
            Assert.That(reply.Response.Result.success, Is.True);
            Assert.That(reply.Response.Result.message, Is.EqualTo("written"));
        }

        [Test]
        public void WaitStartsAtTheWriteNotTheRequest()
        {
            var reply = new SuccorfishModem_PubSub.PendingReply("#A007", 1.0);
            reply.ExpireAt(100.0);
            Assert.That(reply.Response.IsCompleted, Is.False, "still queued: no deadline yet");
            reply.StartAt(100.0);
            reply.ExpireAt(100.5);
            Assert.That(reply.Response.IsCompleted, Is.False);
            reply.ExpireAt(101.0);
            Assert.That(reply.Response.Result.success, Is.False);
        }

        [Test]
        public void AbandonedReplyFails()
        {
            var reply = new SuccorfishModem_PubSub.PendingReply("#A007", 1.0);
            reply.Abandon();
            Assert.That(reply.Response.Result.success, Is.False);
        }

        // serial_ping_interfaces Links.MODEM_LINK: the frame the OWTT leader places its own modem at.
        const string ModemLink = "modem_link";

        [TestCase("lolo_auv_v1.prefab")]
        [TestCase("FloatsamUSV.prefab")]
        [TestCase("sam_auv_v1.prefab")]
        public void ModemSitsOnAPublishedModemLink(string prefab)
        {
            var root = AssetDatabase.LoadAssetAtPath<GameObject>(PrefabDir + prefab);
            var transforms = root.GetComponentsInChildren<Transform>(true);
            var modemLink = transforms.Single(t => t.name == ModemLink);
            var acoustic = transforms.Single(t => t.name == "AcousticTransceiver");

            // A UrdfLink child of base_link is what ROSTransformTreePublisher puts in tf.
            Assert.That(modemLink.parent.name, Is.EqualTo("base_link"));
            Assert.That(modemLink.GetComponent<UrdfLink>(), Is.Not.Null);
            // The transceiver snaps onto that link at start, so the frame and the modem are one place.
            Assert.That(acoustic.GetComponent<LinkAttachment>().linkName, Is.EqualTo(ModemLink));
        }

        [TestCase("smarc/latlon")]
        [TestCase("smarc/battery_percent")]
        public void FloatsamPublishesLatlonAndBatteryOnce(string topic)
        {
            var root = AssetDatabase.LoadAssetAtPath<GameObject>(PrefabDir + "FloatsamUSV.prefab");
            Assert.That(root.GetComponentsInChildren<ROSBehaviour>(true).Count(b => b.topic == topic), Is.EqualTo(1));
        }

        [Test]
        public void BadRegexIsTheCallersError()
        {
            Assert.Throws<ArgumentException>(() => new SuccorfishModem_PubSub.PendingReply("(", 1.0));
        }
    }
}
