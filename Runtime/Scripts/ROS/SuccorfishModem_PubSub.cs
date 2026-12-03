using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using UnityEngine;

using Unity.Robotics.Core; // Clock, TimeStamp
using Unity.Robotics.ROSTCPConnector;
using RosMessageTypes.Std; // StringMsg, BoolMsg
using RosMessageTypes.Succorfish; // TopicsMsg, SerialLineMsg, SerialFrameMsg, SendCommand
using VehicleComponents.Acoustics;
using DefaultNamespace; // Utils
using ROS.Core;

namespace ROS
{
    /// <summary>
    /// A vehicle's Succorfish modem as succorfish_driver presents it on ROS, so the serial_ping_pkg nodes
    /// run against the sim unchanged and no driver runs. Same topics and service, from succorfish_msgs/Topics,
    /// under the robot's namespace:
    ///   tx (String) and tx_bytes (SerialFrame) in; rx (SerialLine, printable frames only), rx_bytes (SerialFrame,
    ///   every frame) and connected (Bool) out; send_command (SendCommand) served.
    /// The modem behind it is an Nm3Modem, or an OwttTeensy wrapping one when TeensyFrontEnd is checked.
    /// Its packets travel through the Transceiver on this GameObject, and only first arrivals reach it.
    /// </summary>
    [AddComponentMenu("Smarc/Acoustics/SuccorfishModem_PubSub")]
    [RequireComponent(typeof(Transceiver))]
    public class SuccorfishModem_PubSub : MonoBehaviour
    {
        [Tooltip("Checked: an owtt_teensy front-end sits between the host and the NM3 ($Y, $K/$G, PPS envelope, #I), as on LoLo and the sticks. Unchecked: a bare NM3. Read once at start.")]
        public bool TeensyFrontEnd = false;

        // succorfish_driver config command_terminator: the driver appends it to every String on tx
        // and to a SendCommand with append_terminator.
        const string CommandTerminator = "\r\n";
        // The ROS-TCP endpoint cannot latch, so connected is repeated for nodes that start later.
        const double ConnectedRepeatS = 1.0;

        // One write to the modem: a tx / tx_bytes command, or a send_command with the reply it waits for.
        class QueuedWrite
        {
            public byte[] Command;
            public PendingReply Reply;
        }

        ISerialModem modem;
        Transceiver transceiver;
        ROSConnection rosCon;
        string rxTopic, rxBytesTopic, connectedTopic, txTopic, txBytesTopic;

        // One host line and the sim time it happened. The outbox drains at the next FixedUpdate, which on a
        // slow frame is later than the acoustic arrival: stamping that wake-up makes an #R look late while
        // its ticks still say the geometric travel, and the follower drops it. TimeS is the modem's time.
        readonly struct TimedHostFrame
        {
            public readonly byte[] Bytes;
            public readonly double TimeS;

            public TimedHostFrame(byte[] bytes, double timeS)
            {
                Bytes = bytes;
                TimeS = timeS;
            }
        }

        // Host frames wait here and go out in order at the next FixedUpdate. A node pairs each #I with the
        // #B before it, and both travel on rx_bytes, so one topic keeps them in order.
        readonly Queue<TimedHostFrame> outbox = new Queue<TimedHostFrame>();
        // The driver's tx session: while a send_command waits for its reply, every later write waits behind it.
        readonly Queue<QueuedWrite> waitingWrites = new Queue<QueuedWrite>();
        PendingReply activeReply;
        double lastConnectedS = double.NegativeInfinity;

        void Start()
        {
            transceiver = GetComponent<Transceiver>();
            var robotGO = Utils.FindParentWithTag(gameObject, "robot", false);
            if(robotGO == null)
            {
                Debug.LogError($"No #robot tagged parent found for {gameObject.name}, the succorfish modem has no namespace. Disabling.");
                enabled = false;
                return;
            }

            modem = TeensyFrontEnd ? (ISerialModem)new OwttTeensy() : new Nm3Modem();

            rosCon = ROSConnection.GetOrCreateInstance();
            rxTopic = ROSBehaviour.NamespacedTopic(robotGO, TopicsMsg.RX_TOPIC);
            rxBytesTopic = ROSBehaviour.NamespacedTopic(robotGO, TopicsMsg.RX_BYTES_TOPIC);
            connectedTopic = ROSBehaviour.NamespacedTopic(robotGO, TopicsMsg.STATUS_TOPIC);
            txTopic = ROSBehaviour.NamespacedTopic(robotGO, TopicsMsg.TX_TOPIC);
            txBytesTopic = ROSBehaviour.NamespacedTopic(robotGO, TopicsMsg.TX_BYTES_TOPIC);
            rosCon.RegisterPublisher<SerialLineMsg>(rxTopic);
            rosCon.RegisterPublisher<SerialFrameMsg>(rxBytesTopic);
            rosCon.RegisterPublisher<BoolMsg>(connectedTopic);
            rosCon.Subscribe<StringMsg>(txTopic, msg => Write(Encoding.UTF8.GetBytes(msg.data + CommandTerminator)));
            rosCon.Subscribe<SerialFrameMsg>(txBytesTopic, OnTxBytes);
            rosCon.ImplementService<SendCommandRequest, SendCommandResponse>(
                ROSBehaviour.NamespacedTopic(robotGO, TopicsMsg.SEND_COMMAND_SERVICE),
                SendCommand);

            transceiver.PacketArrived += OnPacketArrived;
        }

        void OnDestroy()
        {
            // ROSConnection outlives this component: leave nothing pointing at it, and leave no caller waiting.
            if(rosCon == null) return;
            transceiver.PacketArrived -= OnPacketArrived;
            rosCon.Unsubscribe(txTopic);
            rosCon.Unsubscribe(txBytesTopic);
            activeReply?.Abandon();
            foreach(var write in waitingWrites) write.Reply?.Abandon();
        }

        void OnTxBytes(SerialFrameMsg msg)
        {
            // The driver refuses an empty write, so nothing happens here either.
            if(msg.data.Length == 0) return;
            Write(msg.data);
        }

        void OnPacketArrived(AcousticPacket packet)
        {
            // A modem decodes the first arrival of a transmission; its echoes are noise to it.
            if(!packet.IsFirstArrival) return;
            // The line exists when the packet arrives. The coroutine that delivered it may have woken a
            // frame later; the stamp stays the arrival, which is what the ticks were counted from.
            Handle(modem.ReceivePacket(packet.TimeSent, packet.TimeReceived, packet.Data), packet.TimeReceived);
        }

        Task<SendCommandResponse> SendCommand(SendCommandRequest request)
        {
            PendingReply reply;
            try
            {
                reply = new PendingReply(request.expect_regex, request.timeout);
            }
            catch(ArgumentException e)
            {
                // Refused before anything is written, so the caller knows the modem saw nothing.
                return Task.FromResult(new SendCommandResponse { success = false, message = $"bad expect_regex: {e.Message}" });
            }
            string command = request.command + (request.append_terminator ? CommandTerminator : "");
            Write(Encoding.UTF8.GetBytes(command), reply);
            return reply.Response;
        }

        void Write(byte[] command, PendingReply reply = null)
        {
            waitingWrites.Enqueue(new QueuedWrite { Command = command, Reply = reply });
            WriteWhileNoReplyIsAwaited();
        }

        void WriteWhileNoReplyIsAwaited()
        {
            while(activeReply == null && waitingWrites.Count > 0)
            {
                var write = waitingWrites.Dequeue();
                double nowS = Clock.NowTimeInSeconds;
                if(write.Reply != null && write.Reply.Waits)
                {
                    // Registered before the write, so every line the write causes is seen.
                    activeReply = write.Reply;
                    activeReply.IgnoreFramesAlreadyQueued(outbox.Count);
                }
                Handle(modem.ReceiveCommand(nowS, write.Command), nowS);
                write.Reply?.StartAt(nowS);
            }
        }

        void Handle(ModemOutput output, double timeS)
        {
            foreach(var packet in output.Packets) transceiver.Write(packet, timeS);
            foreach(var frame in output.HostFrames) outbox.Enqueue(new TimedHostFrame(frame, timeS));
        }

        void FixedUpdate()
        {
            double nowS = Clock.NowTimeInSeconds;
            Handle(modem.AdvanceTo(nowS), nowS);

            while(outbox.Count > 0) PublishFrame(outbox.Dequeue());

            // Timeouts run on sim time: the replies they wait for come from the sim, paused or not.
            activeReply?.ExpireAt(nowS);
            if(activeReply != null && activeReply.Response.IsCompleted) activeReply = null;
            WriteWhileNoReplyIsAwaited();

            if(nowS - lastConnectedS >= ConnectedRepeatS)
            {
                rosCon.Publish(connectedTopic, new BoolMsg(true));
                lastConnectedS = nowS;
            }
        }

        void PublishFrame(TimedHostFrame frame)
        {
            string line = PrintableLine(frame.Bytes);
            // Every frame, published or not, so the reply's count of frames from before its write stays right.
            activeReply?.SeeFrame(line);
            // The driver drops a blank line entirely; only a data frame goes out as bytes without text.
            if(line == null && !Nm3Modem.TryDataFrameLayout(frame.Bytes, out _, out _)) return;

            var stamp = new TimeStamp(frame.TimeS);
            rosCon.Publish(rxBytesTopic, new SerialFrameMsg(stamp, frame.Bytes));
            if(line == null) return;
            rosCon.Publish(rxTopic, new SerialLineMsg(stamp, line));
        }

        /// <summary>
        /// The SerialLine text for a frame, or null when there is none.
        /// succorfish_driver frame_assembler: a #B/#U whose payload is not printable ASCII is bytes only;
        /// anything else is UTF-8 text (bad bytes replaced) with surrounding whitespace stripped.
        /// </summary>
        internal static string PrintableLine(byte[] frame)
        {
            if(Nm3Modem.TryDataFrameLayout(frame, out int payloadStart, out int payloadBytes))
            {
                for(int i = payloadStart; i < payloadStart + payloadBytes; i++)
                {
                    if(frame[i] < 0x20 || frame[i] > 0x7E) return null;
                }
            }
            string line = Encoding.UTF8.GetString(frame).Trim();
            return line.Length == 0 ? null : line;
        }

        /// <summary>
        /// One send_command's answer, as succorfish_driver gives it. Without expect_regex or timeout it answers
        /// "written" as soon as it is written. Otherwise it collects every rx line after the write; the first
        /// one the regex finds (anywhere in the line) answers it, and at the deadline it answers with what it
        /// has. No regex means it always waits for the deadline.
        /// </summary>
        internal class PendingReply
        {
            readonly Regex expected;
            readonly double timeoutS;
            double deadlineS = double.PositiveInfinity;
            // Frames that were waiting to be published when this was written: they came before the write.
            int framesBeforeWrite;
            readonly List<string> lines = new List<string>();
            readonly TaskCompletionSource<SendCommandResponse> response = new TaskCompletionSource<SendCommandResponse>();

            public Task<SendCommandResponse> Response => response.Task;
            public bool Waits => expected != null || timeoutS > 0;

            /// <summary>Throws ArgumentException for a pattern .NET cannot parse.</summary>
            public PendingReply(string expectRegex, double timeoutS)
            {
                expected = expectRegex == "" ? null : new Regex(expectRegex);
                this.timeoutS = timeoutS;
            }

            /// <summary>The command was written at nowS: the wait, if any, starts now.</summary>
            public void StartAt(double nowS)
            {
                if(!Waits)
                {
                    response.SetResult(new SendCommandResponse { success = true, message = "written" });
                    return;
                }
                deadlineS = nowS + Math.Max(timeoutS, 0);
            }

            public void IgnoreFramesAlreadyQueued(int count)
            {
                framesBeforeWrite = count;
            }

            /// <summary>Every published frame passes here in order; line is its rx text, or null when it has none.</summary>
            public void SeeFrame(string line)
            {
                if(framesBeforeWrite > 0)
                {
                    framesBeforeWrite--;
                    return;
                }
                if(line == null || response.Task.IsCompleted) return;
                lines.Add(line);
                if(expected != null && expected.IsMatch(line)) Answer(line);
            }

            public void ExpireAt(double nowS)
            {
                if(response.Task.IsCompleted || nowS < deadlineS) return;
                Answer(null);
            }

            /// <summary>The modem went away: whatever was or was not written, nobody will reply.</summary>
            public void Abandon()
            {
                if(response.Task.IsCompleted) return;
                response.SetResult(new SendCommandResponse { success = false, lines = lines.ToArray(), message = "modem removed from the sim" });
            }

            void Answer(string matchedLine)
            {
                var reply = new SendCommandResponse { lines = lines.ToArray() };
                if(expected != null)
                {
                    reply.success = matchedLine != null;
                    reply.matched_line = matchedLine ?? "";
                    reply.message = matchedLine != null ? "matched" : "timeout: no matching reply";
                }
                else
                {
                    reply.success = true;
                    reply.message = $"collected {lines.Count} line(s)";
                }
                response.SetResult(reply);
            }
        }
    }
}
