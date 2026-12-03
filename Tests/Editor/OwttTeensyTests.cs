using System.Linq;
using NUnit.Framework;
using VehicleComponents.Acoustics;
using static SmarcAssetsTests.Nm3ModemTests;

namespace SmarcAssetsTests
{
    public class OwttTeensyTests
    {
        static OwttTeensy Configured(string config, double nowS = 0.5)
        {
            var teensy = new OwttTeensy();
            Command(teensy, nowS, config);
            return teensy;
        }

        [Test]
        public void ConfigRepliesAddressThenOk()
        {
            var teensy = new OwttTeensy();
            Assert.That(HostLines(Command(teensy, 0.5, "$Y101R")), Is.EqualTo(new[] { "#A101", "#Y,OK,101,R" }));
            Assert.That(HostLines(Command(teensy, 0.6, "$Y042T0004s")), Is.EqualTo(new[] { "#A042", "#Y,OK,042,T,000,4" }));
            Assert.That(HostLines(Command(teensy, 0.7, "$Y043T0422s")), Is.EqualTo(new[] { "#A043", "#Y,OK,043,T,042,2" }));
            Assert.That(HostLines(Command(teensy, 0.8, "$Y007W\r\n")), Is.EqualTo(new[] { "#A007", "#Y,OK,007,W" }));
        }

        [TestCase("$Y999R", "BAD_OWN_ID")]
        [TestCase("$Y07R", "BAD_OWN_ID")]
        [TestCase("$Y007Wx", "BAD_EXTRA")]
        [TestCase("$Y007Rx", "BAD_ARGS")]
        [TestCase("$Y007T04", "BAD_LISTEN_ID")]
        [TestCase("$Y007T000", "BAD_PERIOD")]
        [TestCase("$Y007T0000s", "BAD_PERIOD")]
        [TestCase("$Y007T0003601s", "BAD_PERIOD")]
        [TestCase("$Y007T0004x", "BAD_PERIOD")]
        [TestCase("$Y007X", "BAD_MODE")]
        public void BadConfigIsReportedAndChangesNothing(string config, string reason)
        {
            var teensy = Configured("$Y101R");
            Assert.That(HostLines(Command(teensy, 1.5, config)), Is.EqualTo(new[] { $"#E,Y,{reason},{config}" }));

            // Still a receiver: a timed broadcast still gives #I.
            var leader = Configured("$Y042T0001s");
            Command(leader, 1.6, "$K05hello");
            var heard = Carry(leader.AdvanceTo(2.0), teensy, 2.0, 0.1);
            Assert.That(HostLines(heard).Last(), Is.EqualTo("#I100000"));
        }

        [Test]
        public void ExperimentCommandsReplyWithTheirValue()
        {
            var teensy = new OwttTeensy();
            Assert.That(HostLines(Command(teensy, 0, "$ZPAYLOADTTL?")), Is.EqualTo(new[] { "#PAYLOADTTL,1" }));
            Assert.That(HostLines(Command(teensy, 0, "$ZPAYLOADTTL=3")), Is.EqualTo(new[] { "#PAYLOADTTL,3" }));
            Assert.That(HostLines(Command(teensy, 0, "$ZPAYLOADTTL=x")), Is.EqualTo(new[] { "#PAYLOADTTL,ERROR" }));
            Assert.That(HostLines(Command(teensy, 0, "$ZPAYLOADTTL=4294967296")), Is.EqualTo(new[] { "#PAYLOADTTL,ERROR" }), "uint32 on the board");
            Assert.That(HostLines(Command(teensy, 0, "$ZPAYLOADTTL?")), Is.EqualTo(new[] { "#PAYLOADTTL,3" }));
            Assert.That(HostLines(Command(teensy, 0, "$ZIGNOREPPSAFTER=30")), Is.EqualTo(new[] { "#IGNOREPPSAFTER,30" }));
            Assert.That(HostLines(Command(teensy, 0, "$ZIGNOREPPSAFTER?")), Is.EqualTo(new[] { "#IGNOREPPSAFTER,30" }));
            Assert.That(HostLines(Command(teensy, 0, "$ZIGNOREPPSAFTER=-1")), Is.EqualTo(new[] { "#IGNOREPPSAFTER,ERROR" }));
        }

        [Test]
        public void LeaderSendsEnvelopedTelemetryOnItsPeriod()
        {
            // Period 2 keys on even seconds. Configured at 0.5, so second 0 is already
            // underway and is not keyed late. The pose has to arrive in the epoch
            // before the key: one stored at 0.6 is stale by second 2.
            var leader = Configured("$Y042T0002s", 0.5);
            Command(leader, 0.6, "$K05stale");
            Assert.That(leader.AdvanceTo(1.0).Packets, Is.Empty, "odd seconds are not keys");

            Command(leader, 1.8, "$K05hello");
            var first = leader.AdvanceTo(2.0);
            Assert.That(HostLines(first), Is.EqualTo(new[] { "$B16" }), "the NM3 acknowledges the scheduled $B");
            Assert.That(AsciiBytes.ToText(first.Packets.Single()), Is.EqualTo("B042T02|0000|P|hello"));

            Command(leader, 2.5, "$K05early");
            Assert.That(leader.AdvanceTo(3.0).Packets, Is.Empty, "odd seconds are not keys");
            Command(leader, 3.8, "$K05hello");
            var second = leader.AdvanceTo(4.02);
            Assert.That(AsciiBytes.ToText(second.Packets.Single()), Is.EqualTo("B042T04|0001|P|hello"));
        }

        [Test]
        public void LeaderFallsBackToGpsAndTelemetryWins()
        {
            var leader = Configured("$Y042T0001s");
            Assert.That(HostLines(Command(leader, 0.6, "$G59.351034,18.068089")), Is.Empty);
            Assert.That(AsciiBytes.ToText(leader.AdvanceTo(1.0).Packets.Single()), Is.EqualTo("B042T01|0000|P|59.351034,18.068089"));

            Command(leader, 1.5, "$G59.351034,18.068089");
            Command(leader, 1.6, "$K02ok");
            Assert.That(AsciiBytes.ToText(leader.AdvanceTo(2.0).Packets.Single()), Is.EqualTo("B042T02|0001|P|ok"));

            // Out of range: ignored, the stored one stays. The telemetry from epoch 1 is stale by epoch 3.
            Command(leader, 2.4, "$G59.351034,18.068089");
            Command(leader, 2.5, "$G99.0,18.0");
            Assert.That(AsciiBytes.ToText(leader.AdvanceTo(3.0).Packets.Single()), Is.EqualTo("B042T03|0002|P|59.351034,18.068089"));
        }

        [Test]
        public void TelemetryTooLongForTheEnvelopeFallsBackToGps()
        {
            var leader = Configured("$Y042T0001s");
            Command(leader, 0.6, "$G59.351034,18.068089");
            // 60 bytes of telemetry plus the 11-byte envelope is over the NM3's 64.
            Command(leader, 0.7, "$K60" + new string('x', 60));
            Assert.That(AsciiBytes.ToText(leader.AdvanceTo(1.0).Packets.Single()), Is.EqualTo("B042T01|0000|P|59.351034,18.068089"));
        }

        [Test]
        public void LookalikeCommandIsNotAConfig()
        {
            var teensy = new OwttTeensy();
            // U+00AD is ignorable under culture-aware matching; the board compares bytes.
            Assert.That(HostLines(Command(teensy, 0.5, "$\u00ADY007R")), Is.EqualTo(new[] { "E" }));
        }

        [Test]
        public void StoredPayloadExpiresAfterTtl()
        {
            var leader = Configured("$Y042T0001s");
            Command(leader, 0.6, "$K05hello");
            Assert.That(leader.AdvanceTo(1.0).Packets.Count, Is.EqualTo(1));
            Assert.That(leader.AdvanceTo(2.0).Packets, Is.Empty, "stored at epoch 0, stale at epoch 2 with TTL 1");

            Command(leader, 2.1, "$ZPAYLOADTTL=0");
            Command(leader, 2.5, "$K05hello");
            Assert.That(leader.AdvanceTo(3.0).Packets.Count, Is.EqualTo(1));
            Assert.That(leader.AdvanceTo(9.0).Packets.Count, Is.EqualTo(1), "TTL 0 keeps it forever");
        }

        [Test]
        public void FollowerTransmitsOnceAfterHearingItsPredecessor()
        {
            var leader = Configured("$Y042T0001s");
            var follower = Configured("$Y043T0422s");
            var other = Configured("$Y044T0001s");
            Command(other, 0.6, "$K05howdy");
            Command(follower, 0.6, "$ZPAYLOADTTL=0");
            Command(follower, 0.7, "$K05there");

            // Hearing somebody else schedules nothing.
            Carry(other.AdvanceTo(1.0), follower, 1.0, 0.1);
            Assert.That(follower.AdvanceTo(4.0).Packets, Is.Empty);

            Command(leader, 4.5, "$K05hello");
            var heard = Carry(leader.AdvanceTo(5.0), follower, 5.0, 0.2);
            Assert.That(HostLines(heard), Is.EqualTo(new[] { "#B04216T05|0000|P|hello", "#E,I,NOT_R" }));

            Assert.That(follower.AdvanceTo(6.0).Packets, Is.Empty);
            Assert.That(AsciiBytes.ToText(follower.AdvanceTo(7.0).Packets.Single()), Is.EqualTo("B043T07|0000|P|there"));
            Assert.That(follower.AdvanceTo(9.0).Packets, Is.Empty, "waits to hear the leader again");
        }

        [Test]
        public void ReceiverReportsTravelTimeAfterTheBroadcast()
        {
            var leader = Configured("$Y042T0001s");
            var receiver = Configured("$Y101R");
            Command(leader, 0.6, "$K05hello");

            var heard = Carry(leader.AdvanceTo(1.0), receiver, 1.0, 0.123457);
            Assert.That(HostLines(heard), Is.EqualTo(new[] { "#B04216T01|0000|P|hello", "#I123457" }));
        }

        [Test]
        public void EnvelopeWithOverlongSequenceIsNotTimed()
        {
            var vanilla = new Nm3Modem();
            Command(vanilla, 0, "$A042");
            var receiver = Configured("$Y101R");
            // 16 hex digits would wrap a signed parse to -1; the board's strtoul rejects it.
            var sent = Command(vanilla, 1.0, "$B25T01|FFFFFFFFFFFFFFFF|P|hi");
            Assert.That(HostLines(Carry(sent, receiver, 1.0, 0.1)).Last(), Is.EqualTo("#E,I,PARSE"));
        }

        [Test]
        public void ReceiverRejectsUntimedAndImplausible()
        {
            var vanilla = new Nm3Modem();
            Command(vanilla, 0, "$A007");
            var receiver = Configured("$Y101R");

            var untimed = Carry(Command(vanilla, 1.0, "$B05Hello"), receiver, 1.0, 0.1);
            Assert.That(HostLines(untimed), Is.EqualTo(new[] { "#B00705Hello", "#E,I,PARSE" }));

            var leader = Configured("$Y042T0001s");
            Command(leader, 1.6, "$K05hello");
            var sent = leader.AdvanceTo(2.0);
            Assert.That(HostLines(Carry(sent, receiver, 2.0, 3.5)).Last(), Is.EqualTo("#E,I,TOF_IMPLAUSIBLE,3500000"));
            Assert.That(HostLines(Carry(sent, receiver, 2.0, -0.01)).Last(), Is.EqualTo("#E,I,TOF_IMPLAUSIBLE,-10000"));
        }

        [Test]
        public void WireModeOnlyForwards()
        {
            var leader = Configured("$Y042T0001s");
            var wire = new OwttTeensy();
            Command(leader, 0.6, "$K05hello");

            var heard = Carry(leader.AdvanceTo(1.0), wire, 1.0, 0.1);
            Assert.That(HostLines(heard), Is.EqualTo(new[] { "#B04216T01|0000|P|hello" }));
            Assert.That(HostLines(Command(wire, 1.5, "$K05hello")), Is.Empty, "$K is never sent to the modem");
            Assert.That(HostLines(Command(wire, 1.5, "$G59.1,18.1")), Is.EqualTo(new[] { "E" }), "outside transmitter mode $G reaches the NM3");
        }

        [Test]
        public void HostBroadcastGoesOutImmediatelyInAnyMode()
        {
            var leader = Configured("$Y042T0004s");
            var sent = Command(leader, 0.7, "$B02OK");
            Assert.That(HostLines(sent), Is.EqualTo(new[] { "$B02" }));
            Assert.That(AsciiBytes.ToText(sent.Packets.Single()), Is.EqualTo("B042OK"));
        }

        [Test]
        public void BinaryTelemetryKeepsItsBytes()
        {
            var leader = Configured("$Y042T0001s");
            var receiver = Configured("$Y101R");
            var dccl = new byte[] { 0x7D, (byte)'\r', (byte)'\n', 0x00, 0xFF };
            leader.ReceiveCommand(0.6, AsciiBytes.Concat(AsciiBytes.FromString("$K05"), dccl));

            var sent = leader.AdvanceTo(1.0);
            Assert.That(sent.Packets.Single(), Is.EqualTo(AsciiBytes.Concat(AsciiBytes.FromString("B042T01|0000|P|"), dccl)));

            var heard = Carry(sent, receiver, 1.0, 0.05);
            Assert.That(heard.HostFrames[0], Is.EqualTo(AsciiBytes.Concat(AsciiBytes.FromString("#B04216T01|0000|P|"), dccl)));
            Assert.That(HostLines(heard)[1], Is.EqualTo("#I50000"));
        }

        [Test]
        public void VanillaPingStillWorksThroughTheTeensy()
        {
            var pinger = Configured("$Y001W");
            var pinged = Configured("$Y002R");

            var request = Command(pinger, 10.0, "$P002");
            Assert.That(HostLines(request), Is.EqualTo(new[] { "$P002" }));
            var reply = Carry(request, pinged, 10.0, 0.1);
            Assert.That(HostLines(Carry(reply, pinger, 10.2, 0.1)), Is.EqualTo(new[] { "#R002T03200" }));
        }
    }
}
