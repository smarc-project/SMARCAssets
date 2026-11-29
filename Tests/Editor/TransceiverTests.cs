using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using VehicleComponents.Acoustics;

namespace SmarcAssetsTests
{
    // Path finding, ids and the arrival delays need physics and coroutines, so they are play-mode only.
    // What is testable here: how one transmission becomes arrivals, and that delivery reaches every listener.
    public class TransceiverTests
    {
        static readonly byte[] Data = AsciiBytes.FromString("B007hello");

        [Test]
        public void EarliestPathIsTheOnlyFirstArrival()
        {
            // Direct path blocked: two echoes, the bottom one shorter.
            var arrivals = AcousticPacket.ArrivalsOf(Data, 41, null, 10.0, new List<float> { 0.30f, 0.25f });

            Assert.That(arrivals.Count, Is.EqualTo(2));
            Assert.That(arrivals[0].IsFirstArrival, Is.True);
            Assert.That(arrivals[1].IsFirstArrival, Is.False);
            Assert.That(arrivals[0].TimeReceived - arrivals[0].TimeSent, Is.EqualTo(0.25).Within(1e-6));
            foreach(var packet in arrivals)
            {
                Assert.That(packet.TransmissionId, Is.EqualTo(41));
                Assert.That(packet.TimeSent, Is.EqualTo(10.0));
                Assert.That(packet.Data, Is.SameAs(Data));
            }
        }

        [Test]
        public void ArrivalsComeInArrivalOrder()
        {
            // Direct, surface, then two bottom echoes, as the transceiver lists its paths.
            var arrivals = AcousticPacket.ArrivalsOf(Data, 1, null, 0.0, new List<float> { 0.4f, 0.6f, 0.5f, 0.45f });
            var travel = arrivals.ConvertAll(p => (float)(p.TimeReceived - p.TimeSent));
            Assert.That(travel, Is.Ordered);
            Assert.That(travel[0], Is.EqualTo(0.4f).Within(1e-6));
        }

        [Test]
        public void TiedPathsGiveOneFirstArrival()
        {
            var arrivals = AcousticPacket.ArrivalsOf(Data, 1, null, 0.0, new List<float> { 0.2f, 0.2f, 0.5f });
            Assert.That(arrivals.FindAll(p => p.IsFirstArrival).Count, Is.EqualTo(1));
            Assert.That(arrivals[0].IsFirstArrival, Is.True);
        }

        [Test]
        public void NoOpenPathMeansNoArrival()
        {
            Assert.That(AcousticPacket.ArrivalsOf(Data, 1, null, 0.0, new List<float>()), Is.Empty);
        }

        [Test]
        public void DeliveryReachesEveryListener()
        {
            var go = new GameObject("transceiver under test");
            try
            {
                var tx = go.AddComponent<Transceiver>();
                var first = new List<AcousticPacket>();
                var second = new List<AcousticPacket>();
                tx.PacketArrived += first.Add;
                tx.PacketArrived += second.Add;

                var packet = AcousticPacket.ArrivalsOf(Data, 7, null, 1.0, new List<float> { 0.1f })[0];
                tx.Deliver(packet);

                Assert.That(first, Is.EqualTo(new[] { packet }));
                Assert.That(second, Is.EqualTo(new[] { packet }));
            }
            finally
            {
                Object.DestroyImmediate(go);
            }
        }
    }
}
