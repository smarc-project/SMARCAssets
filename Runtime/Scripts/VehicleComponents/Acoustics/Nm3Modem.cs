using System;

namespace VehicleComponents.Acoustics
{
    /// <summary>
    /// A Succorfish Delphis / NM3 modem on its own, as its serial port behaves.
    /// Commands and replies follow "NM3 Acoustic Modem Serial Commands", firmware 1.6.0 (vendor/succorfish in serial_ping_pkg).
    /// Modelled: $A, $B, $U, $P and the #B, #U, #R, #TO they lead to. Any other command answers E.
    /// </summary>
    public class Nm3Modem : ISerialModem
    {
        // The manual: "<xx> is the number of transmitted bytes as two ASCII decimal digits (02-64)".
        public const int MinPayloadBytes = 2;
        public const int MaxPayloadBytes = 64;
        public const int MaxAddress = 255;

        // $P replies #R<xxx>T<ttttt>, round-trip propagation counted at 16 kHz: range = ticks * c * 3.125e-5.
        const double RoundTripTicksPerSecond = 16000.0;
        // The manual gives no ping timeout. 4 s is a round trip of 3 km, beyond what these modems reach.
        const double PingTimeoutS = 4.0;
        // A real modem boots with the address last stored by $A. Every host here sets one before talking.
        const int BootAddress = 0;

        // First byte of every packet this modem puts on the water. The rest of the layout is per kind:
        //   Broadcast    B<src:3><payload>
        //   Unicast      U<dst:3><payload>
        //   PingRequest  P<src:3><dst:3>
        //   PingReply    R<src:3><dst:3><request one-way us>
        const int KindAndAddressBytes = 4;
        const int KindAndTwoAddressesBytes = 7;
        enum PacketKind : byte
        {
            Broadcast = (byte)'B',
            Unicast = (byte)'U',
            PingRequest = (byte)'P',
            PingReply = (byte)'R',
        }

        int address = BootAddress;
        int? pingTarget;
        double pingSentS;

        public ModemOutput ReceiveCommand(double nowS, byte[] command)
        {
            var output = AdvanceTo(nowS);
            var cmd = CutCommand(command);
            if(cmd.Length < 2 || cmd[0] != '$')
            {
                output.HostFrames.Add(AsciiBytes.FromString("E"));
                return output;
            }

            switch((char)cmd[1])
            {
                case 'A': SetAddress(cmd, output); break;
                case 'B': Broadcast(cmd, output); break;
                case 'U': Unicast(cmd, output); break;
                case 'P': Ping(nowS, cmd, output); break;
                default: output.HostFrames.Add(AsciiBytes.FromString("E")); break;
            }
            return output;
        }

        public ModemOutput ReceivePacket(double sentS, double receivedS, byte[] packet)
        {
            var output = AdvanceTo(receivedS);
            // Every kind carries at least a three-digit address after its kind byte.
            // Anything shorter did not come from a modem, and a real one would not decode it.
            if(packet.Length < KindAndAddressBytes || !AsciiBytes.TryDigits(packet, 1, 3, out int firstAddress)) return output;

            switch((PacketKind)packet[0])
            {
                case PacketKind.Broadcast:
                {
                    var payload = AsciiBytes.Slice(packet, KindAndAddressBytes);
                    var header = AsciiBytes.FromString($"#B{firstAddress:D3}{payload.Length:D2}");
                    output.HostFrames.Add(AsciiBytes.Concat(header, payload));
                    break;
                }

                case PacketKind.Unicast:
                    // Unicast reaches every modem in range; only the addressed one reports it, without the sender.
                    if(firstAddress == address)
                    {
                        var payload = AsciiBytes.Slice(packet, KindAndAddressBytes);
                        output.HostFrames.Add(AsciiBytes.Concat(AsciiBytes.FromString($"#U{payload.Length:D2}"), payload));
                    }
                    break;

                case PacketKind.PingRequest:
                    if(!AsciiBytes.TryDigits(packet, KindAndAddressBytes, 3, out int pingedAddress) || pingedAddress != address) break;
                    // The real modem answers after a fixed turnaround and the pinger subtracts it.
                    // Here the reply carries the request's own travel time instead, so the pinger
                    // adds two medium-measured legs and our processing delay never enters the range.
                    long requestTravelUs = (long)Math.Round((receivedS - sentS) * 1e6);
                    output.Packets.Add(AsciiBytes.FromString($"{(char)PacketKind.PingReply}{address:D3}{firstAddress:D3}{requestTravelUs}"));
                    break;

                case PacketKind.PingReply:
                    if(!AsciiBytes.TryDigits(packet, KindAndAddressBytes, 3, out int pingerAddress) || pingerAddress != address) break;
                    if(pingTarget != firstAddress) break;
                    string requestUsText = AsciiBytes.ToText(AsciiBytes.Slice(packet, KindAndTwoAddressesBytes));
                    if(!AsciiBytes.TryUnsigned(requestUsText, out ulong requestUs)) break;
                    double roundTripS = requestUs * 1e-6 + (receivedS - sentS);
                    long ticks = (long)Math.Round(roundTripS * RoundTripTicksPerSecond);
                    output.HostFrames.Add(AsciiBytes.FromString($"#R{firstAddress:D3}T{ticks:D5}"));
                    pingTarget = null;
                    break;
            }
            return output;
        }

        public ModemOutput AdvanceTo(double nowS)
        {
            var output = new ModemOutput();
            if(pingTarget.HasValue && nowS - pingSentS > PingTimeoutS)
            {
                output.HostFrames.Add(AsciiBytes.FromString("#TO"));
                pingTarget = null;
            }
            return output;
        }

        void SetAddress(byte[] cmd, ModemOutput output)
        {
            // $A<xxx>
            if(cmd.Length != 5 || !AsciiBytes.TryDigits(cmd, 2, 3, out int newAddress) || newAddress > MaxAddress)
            {
                output.HostFrames.Add(AsciiBytes.FromString("E"));
                return;
            }
            address = newAddress;
            output.HostFrames.Add(AsciiBytes.FromString($"#A{address:D3}"));
        }

        void Broadcast(byte[] cmd, ModemOutput output)
        {
            // $B<xx><data>
            if(!TryLengthPrefixedLayout(cmd, out int payloadStart, out int payloadBytes)
               || cmd.Length != payloadStart + payloadBytes
               || payloadBytes < MinPayloadBytes || payloadBytes > MaxPayloadBytes)
            {
                output.HostFrames.Add(AsciiBytes.FromString("E"));
                return;
            }
            output.HostFrames.Add(AsciiBytes.FromString($"$B{payloadBytes:D2}"));
            var packetHeader = AsciiBytes.FromString($"{(char)PacketKind.Broadcast}{address:D3}");
            output.Packets.Add(AsciiBytes.Concat(packetHeader, AsciiBytes.Slice(cmd, payloadStart)));
        }

        void Unicast(byte[] cmd, ModemOutput output)
        {
            // $U<xxx><yy><data>
            if(!TryLengthPrefixedLayout(cmd, out int payloadStart, out int payloadBytes)
               || cmd.Length != payloadStart + payloadBytes
               || payloadBytes < MinPayloadBytes || payloadBytes > MaxPayloadBytes
               || !AsciiBytes.TryDigits(cmd, 2, 3, out int destination) || destination > MaxAddress)
            {
                output.HostFrames.Add(AsciiBytes.FromString("E"));
                return;
            }
            output.HostFrames.Add(AsciiBytes.FromString($"$U{destination:D3}{payloadBytes:D2}"));
            var packetHeader = AsciiBytes.FromString($"{(char)PacketKind.Unicast}{destination:D3}");
            output.Packets.Add(AsciiBytes.Concat(packetHeader, AsciiBytes.Slice(cmd, payloadStart)));
        }

        void Ping(double nowS, byte[] cmd, ModemOutput output)
        {
            // $P<xxx>
            if(cmd.Length != 5 || !AsciiBytes.TryDigits(cmd, 2, 3, out int target) || target > MaxAddress)
            {
                output.HostFrames.Add(AsciiBytes.FromString("E"));
                return;
            }
            output.HostFrames.Add(AsciiBytes.FromString($"$P{target:D3}"));
            output.Packets.Add(AsciiBytes.FromString($"{(char)PacketKind.PingRequest}{address:D3}{target:D3}"));
            // A new ping replaces one still waiting: the modem tracks a single ack.
            pingTarget = target;
            pingSentS = nowS;
        }


        // ---- NM3 serial framing, also read by the Teensy layer on top ----

        /// <summary>
        /// Header of a length-prefixed host command: $B/$K are $X<nn>, $U/$M/$E are $X<aaa><nn>.
        /// False when the bytes are not such a command or the header is malformed.
        /// </summary>
        internal static bool TryLengthPrefixedLayout(byte[] cmd, out int payloadStart, out int payloadBytes)
        {
            payloadStart = 0;
            payloadBytes = 0;
            if(cmd.Length < 2 || cmd[0] != '$') return false;
            switch((char)cmd[1])
            {
                case 'B':
                case 'K':
                    payloadStart = 4;
                    return AsciiBytes.TryDigits(cmd, 2, 2, out payloadBytes);
                case 'U':
                case 'M':
                case 'E':
                    payloadStart = 7;
                    return AsciiBytes.TryDigits(cmd, 2, 3, out _) && AsciiBytes.TryDigits(cmd, 5, 2, out payloadBytes);
                default:
                    return false;
            }
        }

        /// <summary>
        /// Header of a received data frame: #B<aaa><nn> or #U<nn>.
        /// False when the frame is neither or its length runs past the end.
        /// </summary>
        internal static bool TryDataFrameLayout(byte[] frame, out int payloadStart, out int payloadBytes)
        {
            payloadStart = 0;
            payloadBytes = 0;
            if(frame.Length < 2 || frame[0] != '#') return false;
            bool ok;
            if(frame[1] == 'B')
            {
                payloadStart = 7;
                ok = AsciiBytes.TryDigits(frame, 2, 3, out _) && AsciiBytes.TryDigits(frame, 5, 2, out payloadBytes);
            }
            else if(frame[1] == 'U')
            {
                payloadStart = 4;
                ok = AsciiBytes.TryDigits(frame, 2, 2, out payloadBytes);
            }
            else return false;
            return ok && frame.Length >= payloadStart + payloadBytes;
        }

        /// <summary>
        /// One host command without its line ending.
        /// A length-prefixed command keeps every payload byte, CR and LF included, and drops only
        /// a CRLF after the payload (the driver appends one to every String). Anything else loses trailing CR/LF.
        /// </summary>
        internal static byte[] CutCommand(byte[] raw)
        {
            if(TryLengthPrefixedLayout(raw, out int payloadStart, out int payloadBytes))
            {
                int end = payloadStart + payloadBytes;
                if(raw.Length >= end && OnlyLineEnd(raw, end)) return AsciiBytes.Slice(raw, 0, end);
                return raw;
            }
            int n = raw.Length;
            while(n > 0 && (raw[n - 1] == '\r' || raw[n - 1] == '\n')) n--;
            return AsciiBytes.Slice(raw, 0, n);
        }

        static bool OnlyLineEnd(byte[] bytes, int start)
        {
            for(int i = start; i < bytes.Length; i++)
            {
                if(bytes[i] != '\r' && bytes[i] != '\n') return false;
            }
            return true;
        }
    }
}
