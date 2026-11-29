using System.Linq;
using NUnit.Framework;
using VehicleComponents.Acoustics;

namespace SmarcAssetsTests
{
    public class Nm3ModemTests
    {
        internal static string[] HostLines(ModemOutput output) => output.HostFrames.Select(AsciiBytes.ToText).ToArray();

        internal static ModemOutput Command(ISerialModem modem, double nowS, string command) =>
            modem.ReceiveCommand(nowS, AsciiBytes.FromString(command));

        // Hands every packet in `sent` to `listener` as the medium would, travelS later.
        internal static ModemOutput Carry(ModemOutput sent, ISerialModem listener, double sentS, double travelS)
        {
            var heard = new ModemOutput();
            foreach(var packet in sent.Packets) heard.Append(listener.ReceivePacket(sentS, sentS + travelS, packet));
            return heard;
        }

        static Nm3Modem ModemAt(int address)
        {
            var modem = new Nm3Modem();
            modem.ReceiveCommand(0, AsciiBytes.FromString($"$A{address:D3}"));
            return modem;
        }

        [Test]
        public void SetAddressConfirmsOrRejects()
        {
            var modem = new Nm3Modem();
            Assert.That(HostLines(Command(modem, 0, "$A007")), Is.EqualTo(new[] { "#A007" }));
            Assert.That(HostLines(Command(modem, 0, "$A500")), Is.EqualTo(new[] { "E" }));
            Assert.That(HostLines(Command(modem, 0, "$A07")), Is.EqualTo(new[] { "E" }));
        }

        [Test]
        public void BroadcastReachesListenerAsHashB()
        {
            var sender = ModemAt(7);
            var listener = ModemAt(42);

            var sent = Command(sender, 1.0, "$B05Hello\r\n");
            Assert.That(HostLines(sent), Is.EqualTo(new[] { "$B05" }));
            Assert.That(sent.Packets.Count, Is.EqualTo(1));

            Assert.That(HostLines(Carry(sent, listener, 1.0, 0.2)), Is.EqualTo(new[] { "#B00705Hello" }));
        }

        [Test]
        public void BroadcastKeepsBinaryPayloadWithLineEnds()
        {
            var sender = ModemAt(7);
            var listener = ModemAt(42);
            var payload = new byte[] { 0x7D, (byte)'\r', (byte)'\n', 0x00, 0xFF };

            var sent = sender.ReceiveCommand(0, AsciiBytes.Concat(AsciiBytes.FromString("$B05"), payload));
            var heard = Carry(sent, listener, 0, 0.1);

            Assert.That(heard.HostFrames.Single(), Is.EqualTo(AsciiBytes.Concat(AsciiBytes.FromString("#B00705"), payload)));
        }

        [Test]
        public void BroadcastWithWrongLengthIsAnError()
        {
            var modem = ModemAt(7);
            Assert.That(HostLines(Command(modem, 0, "$B05Hell")), Is.EqualTo(new[] { "E" }));
            Assert.That(HostLines(Command(modem, 0, "$B01H")), Is.EqualTo(new[] { "E" }), "the manual's minimum is 2 bytes");
            Assert.That(Command(modem, 0, "$B05Hell").Packets, Is.Empty);
        }

        [Test]
        public void UnicastOnlyReachesItsAddress()
        {
            var sender = ModemAt(7);
            var addressed = ModemAt(42);
            var bystander = ModemAt(43);

            var sent = Command(sender, 0, "$U04205Hello");
            Assert.That(HostLines(sent), Is.EqualTo(new[] { "$U04205" }));
            Assert.That(HostLines(Carry(sent, addressed, 0, 0.1)), Is.EqualTo(new[] { "#U05Hello" }));
            Assert.That(HostLines(Carry(sent, bystander, 0, 0.1)), Is.Empty);
        }

        [Test]
        public void PingRoundTripCountsBothLegsAt16kHz()
        {
            var pinger = ModemAt(1);
            var pinged = ModemAt(2);

            var request = Command(pinger, 10.0, "$P002");
            Assert.That(HostLines(request), Is.EqualTo(new[] { "$P002" }));

            // The pinged modem prints nothing and answers; its own delay must not enter the range.
            var reply = Carry(request, pinged, 10.0, 0.1);
            Assert.That(HostLines(reply), Is.Empty);
            Assert.That(reply.Packets.Count, Is.EqualTo(1));

            // 0.1 s out, 0.12 s back: 0.22 s round trip is 3520 ticks, whenever the reply left.
            var result = Carry(reply, pinger, 10.5, 0.12);
            Assert.That(HostLines(result), Is.EqualTo(new[] { "#R002T03520" }));
        }

        [Test]
        public void PingNobodyAnswersTimesOut()
        {
            var pinger = ModemAt(1);
            Command(pinger, 10.0, "$P099");
            Assert.That(HostLines(pinger.AdvanceTo(13.0)), Is.Empty);
            Assert.That(HostLines(pinger.AdvanceTo(14.5)), Is.EqualTo(new[] { "#TO" }));
            Assert.That(HostLines(pinger.AdvanceTo(20.0)), Is.Empty);
        }

        [Test]
        public void TeensyCommandsAreErrorsToAVanillaModem()
        {
            var modem = ModemAt(7);
            Assert.That(HostLines(Command(modem, 0, "$Y007R")), Is.EqualTo(new[] { "E" }));
            Assert.That(HostLines(Command(modem, 0, "$G59.1,18.1")), Is.EqualTo(new[] { "E" }));
            Assert.That(HostLines(Command(modem, 0, "hello")), Is.EqualTo(new[] { "E" }));
        }

        [Test]
        public void GarbageOnTheWaterIsIgnored()
        {
            var modem = ModemAt(7);
            var heard = modem.ReceivePacket(0, 0.1, AsciiBytes.FromString("Xyz"));
            Assert.That(heard.HostFrames, Is.Empty);
            Assert.That(heard.Packets, Is.Empty);
        }
    }
}
