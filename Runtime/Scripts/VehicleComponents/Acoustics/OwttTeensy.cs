using System;
using System.Globalization;

namespace VehicleComponents.Acoustics
{
    /// <summary>
    /// The owtt_teensy front-end with an NM3 behind it, as the host sees its serial port.
    /// Follows ~/Arduino/succor-sketches/owtt_teensy (owtt_radio.cpp, owtt_clock.cpp, owtt_config.h).
    ///
    /// The Teensy answers $Y, $G, $K and $Z itself and forwards every other command to its NM3,
    /// exactly like the firmware. Every NM3 line reaches the host first; the Teensy then adds #Y, #I and errors.
    ///
    /// Sim differences from the board, all because the sim clock is perfect:
    ///   - PPS is every whole sim second and never lost, so payloads always carry P and #I needs no UTC binding.
    ///   - #I is the medium's own TimeReceived - TimeSent, not a capture against the envelope second.
    ///   - The NM3 confirms $A inside the same call, so a $Y is never pending and #E,Y,BUSY cannot happen.
    ///   - $ZIGNOREPPSAFTER is acknowledged and remembered but has nothing to ignore.
    ///   - #J, #OWTT, #TEMPMON, #TXWARN, GNSS and OCXO commands are not modelled; nothing on the host reads them.
    /// One class because it ports one firmware file's host protocol; most of its length is the $Y/$Z/envelope parsers.
    /// </summary>
    public class OwttTeensy : ISerialModem
    {
        // owtt_config.h GPS_MAX: the largest $G / $K payload the board stores.
        const int MaxStoredPayloadBytes = 64;
        // owtt_config.h OWTT_MAX_PLAUSIBLE_TOF_US. A one-way time past 3 s is a #B paired with the wrong
        // transmission (the leader period is 4 s), never a range.
        const double MaxPlausibleTravelS = 3.0;
        // owtt_radio.cpp parse_period_pps_strict.
        const int MaxPeriodEpochs = 3600;
        // owtt_state.cpp payload_valid_epochs: a stored $G/$K goes stale one epoch after the next.
        const uint BootPayloadTtlEpochs = 1;
        // $Y<id>T<listen><period>: listen 000 means first transmitter, which needs nobody to go before it.
        const int NoPredecessor = 0;

        enum TeensyMode { Wire, Receiver, Transmitter }

        // owtt_config.h BridgeConfig: what one $Y sets.
        struct TeensyConfig
        {
            public TeensyMode Mode;
            public int OwnAddress;
            public int ListenAddress;
            public int PeriodEpochs;
        }

        readonly Nm3Modem modem = new Nm3Modem();

        // The board boots in wire mode.
        TeensyConfig config = new TeensyConfig { Mode = TeensyMode.Wire, ListenAddress = NoPredecessor, PeriodEpochs = 1 };

        // Whole sim seconds seen so far; each new one is a PPS edge. Null until the first call, the board's boot.
        long? epoch;
        bool txScheduled;
        long nextTxEpoch;
        // The first transmitter keys a UTC second at most once. The second already
        // underway when it is configured is not keyed late.
        long? keyedEpoch;
        int txSequence;

        // Latest host payloads. Telemetry ($K) wins over GPS ($G) when both are fresh, as on the board.
        byte[] telemetry;
        long telemetryEpoch;
        byte[] gps;
        long gpsEpoch;
        uint payloadTtlEpochs = BootPayloadTtlEpochs;
        uint ignorePpsAfterS;

        bool IsFirstTransmitter => config.ListenAddress == NoPredecessor;

        public ModemOutput ReceiveCommand(double nowS, byte[] command)
        {
            var output = AdvanceTo(nowS);
            var cmd = Nm3Modem.CutCommand(command);

            // A complete length-prefixed $B/$K/$U/$M/$E may hold any byte, so it never goes through the line parser.
            if(Nm3Modem.TryLengthPrefixedLayout(cmd, out int payloadStart, out int payloadBytes)
               && cmd.Length == payloadStart + payloadBytes)
            {
                // $K is the Teensy's own: stored in transmitter mode, dropped otherwise, never sent to the modem.
                if(cmd[1] == 'K')
                {
                    if(config.Mode == TeensyMode.Transmitter) StoreTelemetry(AsciiBytes.Slice(cmd, payloadStart));
                    return output;
                }
                output.Append(modem.ReceiveCommand(nowS, cmd));
                return output;
            }

            // The board copies a line into a C string; one with a NUL in it is dropped there.
            if(Array.IndexOf(cmd, (byte)0) >= 0) return output;
            string line = AsciiBytes.ToText(cmd).Trim(' ', '\t');
            if(line.Length == 0) return output;

            if(TryAnswerZCommand(line, output)) return output;
            if(line.StartsWith("$Y", StringComparison.Ordinal))
            {
                RequestConfig(nowS, line, output);
                return output;
            }
            // $G and the ASCII form of $K are Teensy commands only in transmitter mode.
            // In any other mode the board forwards them, and the NM3 answers E.
            if(config.Mode == TeensyMode.Transmitter && line.StartsWith("$G", StringComparison.Ordinal))
            {
                StoreGps(line.Substring(2));
                return output;
            }
            if(config.Mode == TeensyMode.Transmitter && line.StartsWith("$K", StringComparison.Ordinal))
            {
                StoreTelemetry(AsciiBytes.FromString(line.Substring(2)));
                return output;
            }
            output.Append(modem.ReceiveCommand(nowS, AsciiBytes.FromString(line)));
            return output;
        }

        public ModemOutput ReceivePacket(double sentS, double receivedS, byte[] packet)
        {
            var output = AdvanceTo(receivedS);
            var heard = modem.ReceivePacket(sentS, receivedS, packet);
            output.Packets.AddRange(heard.Packets);
            foreach(var frame in heard.HostFrames)
            {
                // The raw modem frame always reaches the host before anything the Teensy adds.
                output.HostFrames.Add(frame);
                if(config.Mode == TeensyMode.Wire) continue;
                if(!Nm3Modem.TryDataFrameLayout(frame, out int payloadStart, out int payloadBytes)) continue;
                var payload = AsciiBytes.Slice(frame, payloadStart, payloadStart + payloadBytes);
                ReportTravelTime(payload, receivedS - sentS, output);
                ScheduleAfterPredecessor(frame);
            }
            return output;
        }

        public ModemOutput AdvanceTo(double nowS)
        {
            var output = modem.AdvanceTo(nowS);

            long nowEpoch = (long)Math.Floor(nowS);
            if(epoch == null)
            {
                // The first call is the board's boot: no edge has happened yet.
                epoch = nowEpoch;
                return output;
            }
            if(nowEpoch <= epoch) return output;

            // A sim step longer than a second crosses several edges. The board counts them all at once
            // and transmits once, the same as after a holdover gap. A key second that the jump
            // landed past is dropped, not sent late.
            epoch = nowEpoch;
            ExpireStalePayloads();
            if(config.Mode != TeensyMode.Transmitter) return output;

            // The first leader keys only on seconds that are a multiple of its period, as the
            // board does on the UTC second. A follower waits to hear its predecessor again.
            if(IsFirstTransmitter)
            {
                if(epoch.Value % config.PeriodEpochs != 0 || keyedEpoch == epoch) return output;
                keyedEpoch = epoch;
                TransmitStoredPayload(nowS, output);
                return output;
            }
            if(!txScheduled || epoch < nextTxEpoch) return output;
            txScheduled = false;
            TransmitStoredPayload(nowS, output);
            return output;
        }

        void RequestConfig(double nowS, string line, ModemOutput output)
        {
            // $Y<own_id><mode><args>: $Y007W, $Y101R, $Y042T0004s, $Y043T0424s
            var candidate = new TeensyConfig { ListenAddress = NoPredecessor, PeriodEpochs = 1 };
            if(!TryAddress(line, 2, out candidate.OwnAddress))
            {
                ConfigError(output, "BAD_OWN_ID", line);
                return;
            }
            char modeCode = line.Length > 5 ? char.ToUpperInvariant(line[5]) : '\0';
            string args = line.Length > 6 ? line.Substring(6) : "";

            switch(modeCode)
            {
                case 'W':
                    if(args.Length != 0)
                    {
                        ConfigError(output, "BAD_EXTRA", line);
                        return;
                    }
                    candidate.Mode = TeensyMode.Wire;
                    break;
                case 'R':
                    if(args.Length != 0)
                    {
                        ConfigError(output, "BAD_ARGS", line);
                        return;
                    }
                    candidate.Mode = TeensyMode.Receiver;
                    break;
                case 'T':
                    if(!TryAddress(args, 0, out candidate.ListenAddress))
                    {
                        ConfigError(output, "BAD_LISTEN_ID", line);
                        return;
                    }
                    if(!TryPeriod(args.Substring(3), out candidate.PeriodEpochs))
                    {
                        ConfigError(output, "BAD_PERIOD", line);
                        return;
                    }
                    candidate.Mode = TeensyMode.Transmitter;
                    break;
                default:
                    ConfigError(output, "BAD_MODE", line);
                    return;
            }

            // The board applies the new mode only once the modem confirms the address with exactly #A<id>.
            string expectedAck = $"#A{candidate.OwnAddress:D3}";
            var reply = modem.ReceiveCommand(nowS, AsciiBytes.FromString($"$A{candidate.OwnAddress:D3}"));
            output.Packets.AddRange(reply.Packets);
            foreach(var frame in reply.HostFrames)
            {
                output.HostFrames.Add(frame);
                string modemLine = AsciiBytes.ToText(frame);
                if(modemLine == expectedAck) ApplyConfig(candidate, output);
                else if(modemLine == "E") ConfigError(output, "ADDRESS_REJECTED", line);
            }
        }

        void ApplyConfig(TeensyConfig applied, ModemOutput output)
        {
            config = applied;
            txScheduled = false;
            // The first transmitter keys on its UTC seconds from here on, not the second
            // already in progress. A follower starts when it hears its predecessor.
            if(config.Mode == TeensyMode.Transmitter && IsFirstTransmitter)
            {
                keyedEpoch = epoch;
            }

            string own = $"{config.OwnAddress:D3}";
            string reply;
            switch(config.Mode)
            {
                case TeensyMode.Transmitter: reply = $"#Y,OK,{own},T,{config.ListenAddress:D3},{config.PeriodEpochs}"; break;
                case TeensyMode.Receiver: reply = $"#Y,OK,{own},R"; break;
                default: reply = $"#Y,OK,{own},W"; break;
            }
            output.HostFrames.Add(AsciiBytes.FromString(reply));
        }

        static void ConfigError(ModemOutput output, string reason, string line)
        {
            output.HostFrames.Add(AsciiBytes.FromString($"#E,Y,{reason},{line}"));
        }

        bool TryAnswerZCommand(string line, ModemOutput output)
        {
            const string ttlPrefix = "$ZPAYLOADTTL=";
            const string ignorePpsPrefix = "$ZIGNOREPPSAFTER=";

            if(line == "$ZPAYLOADTTL?")
            {
                output.HostFrames.Add(AsciiBytes.FromString($"#PAYLOADTTL,{payloadTtlEpochs}"));
                return true;
            }
            if(line.StartsWith(ttlPrefix, StringComparison.Ordinal))
            {
                // The board's field is uint32; anything that does not fit is an error, not a wrap.
                if(!AsciiBytes.TryUnsigned(line.Substring(ttlPrefix.Length), out ulong ttl) || ttl > uint.MaxValue)
                {
                    output.HostFrames.Add(AsciiBytes.FromString("#PAYLOADTTL,ERROR"));
                    return true;
                }
                payloadTtlEpochs = (uint)ttl;
                // The new TTL counts from now for what is already stored.
                gpsEpoch = epoch.Value;
                telemetryEpoch = epoch.Value;
                output.HostFrames.Add(AsciiBytes.FromString($"#PAYLOADTTL,{ttl}"));
                return true;
            }
            if(line == "$ZIGNOREPPSAFTER?")
            {
                output.HostFrames.Add(AsciiBytes.FromString($"#IGNOREPPSAFTER,{ignorePpsAfterS}"));
                return true;
            }
            if(line.StartsWith(ignorePpsPrefix, StringComparison.Ordinal))
            {
                if(!AsciiBytes.TryUnsigned(line.Substring(ignorePpsPrefix.Length), out ulong seconds) || seconds > uint.MaxValue)
                {
                    output.HostFrames.Add(AsciiBytes.FromString("#IGNOREPPSAFTER,ERROR"));
                    return true;
                }
                ignorePpsAfterS = (uint)seconds;
                output.HostFrames.Add(AsciiBytes.FromString($"#IGNOREPPSAFTER,{seconds}"));
                return true;
            }
            return false;
        }

        void StoreGps(string latLon)
        {
            // The board silently ignores a $G that is not <lat>,<lon> in range.
            if(!LooksLikeLatLon(latLon) || latLon.Length < 2 || latLon.Length > MaxStoredPayloadBytes) return;
            gps = AsciiBytes.FromString(latLon);
            gpsEpoch = epoch.Value;
        }

        void StoreTelemetry(byte[] payload)
        {
            if(payload.Length < 1 || payload.Length > MaxStoredPayloadBytes) return;
            telemetry = payload;
            telemetryEpoch = epoch.Value;
        }

        void ExpireStalePayloads()
        {
            // TTL 0 keeps a payload forever (bench use).
            if(payloadTtlEpochs == 0) return;
            if(gps != null && epoch.Value - gpsEpoch > payloadTtlEpochs) gps = null;
            if(telemetry != null && epoch.Value - telemetryEpoch > payloadTtlEpochs) telemetry = null;
        }

        void TransmitStoredPayload(double nowS, ModemOutput output)
        {
            // execute_auto_tx_if_due: telemetry first, and if that cannot go (missing, or too long
            // for one frame with its envelope) the GPS fix instead.
            if(TryTransmitEnveloped(nowS, telemetry, output)) return;
            TryTransmitEnveloped(nowS, gps, output);
        }

        bool TryTransmitEnveloped(double nowS, byte[] application, ModemOutput output)
        {
            // Both payloads need two bytes, as in send_latest_telemetry_broadcast / send_latest_gps_broadcast.
            if(application == null || application.Length < 2) return false;

            // T<ss>|<seq:hex>|P|<application>. ss is the transmit second of the minute;
            // the receiver resolves the minute itself. P: PPS-locked, so there is no holdover field.
            var envelope = AsciiBytes.FromString($"T{epoch.Value % 60:D2}|{txSequence:X4}|P|");
            int payloadBytes = envelope.Length + application.Length;
            // Too long for one NM3 frame: the board does not send it (and warns only if $ZTXWARN=1).
            if(payloadBytes > Nm3Modem.MaxPayloadBytes) return false;

            var payload = AsciiBytes.Concat(envelope, application);
            var command = AsciiBytes.Concat(AsciiBytes.FromString($"$B{payloadBytes:D2}"), payload);
            output.Append(modem.ReceiveCommand(nowS, command));
            txSequence = (txSequence + 1) & 0xFFFF;
            return true;
        }

        void ReportTravelTime(byte[] payload, double travelS, ModemOutput output)
        {
            // Only a receiver measures. The board says so for every data frame in transmitter mode.
            if(config.Mode != TeensyMode.Receiver)
            {
                output.HostFrames.Add(AsciiBytes.FromString("#E,I,NOT_R"));
                return;
            }
            if(!HasTimestampEnvelope(payload))
            {
                output.HostFrames.Add(AsciiBytes.FromString("#E,I,PARSE"));
                return;
            }
            long travelUs = (long)Math.Round(travelS * 1e6);
            if(travelS < 0 || travelS > MaxPlausibleTravelS)
            {
                output.HostFrames.Add(AsciiBytes.FromString($"#E,I,TOF_IMPLAUSIBLE,{travelUs}"));
                return;
            }
            output.HostFrames.Add(AsciiBytes.FromString($"#I{travelUs}"));
        }

        void ScheduleAfterPredecessor(byte[] frame)
        {
            if(config.Mode != TeensyMode.Transmitter || IsFirstTransmitter) return;
            // Only a broadcast names its sender.
            if(frame[1] != 'B' || !AsciiBytes.TryDigits(frame, 2, 3, out int source) || source != config.ListenAddress) return;
            nextTxEpoch = epoch.Value + config.PeriodEpochs;
            txScheduled = true;
        }

        /// <summary>
        /// T<ss>|<seq:hex>|<P|H|W>[|<holdover:hex>]|<application>, as owtt_radio.cpp parse_timestamp_envelope reads it.
        /// </summary>
        static bool HasTimestampEnvelope(byte[] payload)
        {
            string text = AsciiBytes.ToText(payload);
            if(text.Length < 8 || text[0] != 'T') return false;
            string[] fields = text.Split(new[] { '|' }, 4);
            if(fields.Length < 4) return false;
            if(!AsciiBytes.TryUnsigned(fields[0].Substring(1), out ulong second) || second > 59) return false;
            if(!AsciiBytes.TryHex(fields[1], out ulong sequence) || sequence > 0xFFFF) return false;
            if(fields[2] != "P" && fields[2] != "H" && fields[2] != "W") return false;

            string application = fields[3];
            if(fields[2] == "H")
            {
                // Holdover adds the age in hex before the application.
                int bar = application.IndexOf('|');
                if(bar <= 0 || !AsciiBytes.TryHex(application.Substring(0, bar), out _)) return false;
                application = application.Substring(bar + 1);
            }
            return application.Length >= 1 && application.Length <= MaxStoredPayloadBytes;
        }

        static bool LooksLikeLatLon(string text)
        {
            int comma = text.IndexOf(',');
            if(comma <= 0) return false;
            const NumberStyles style = NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint;
            if(!double.TryParse(text.Substring(0, comma), style, CultureInfo.InvariantCulture, out double lat)) return false;
            if(!double.TryParse(text.Substring(comma + 1), style, CultureInfo.InvariantCulture, out double lon)) return false;
            return lat >= -90 && lat <= 90 && lon >= -180 && lon <= 180;
        }

        static bool TryAddress(string text, int offset, out int address)
        {
            return AsciiBytes.TryDigits(AsciiBytes.FromString(text), offset, 3, out address) && address <= Nm3Modem.MaxAddress;
        }

        static bool TryPeriod(string text, out int period)
        {
            // <digits>[s|S], 1..3600 epochs.
            period = 0;
            if(text.EndsWith("s", StringComparison.Ordinal) || text.EndsWith("S", StringComparison.Ordinal))
            {
                text = text.Substring(0, text.Length - 1);
            }
            if(!AsciiBytes.TryUnsigned(text, out ulong value) || value < 1 || value > MaxPeriodEpochs) return false;
            period = (int)value;
            return true;
        }
    }
}
