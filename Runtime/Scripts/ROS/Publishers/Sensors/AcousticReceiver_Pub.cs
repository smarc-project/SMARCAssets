using System.Collections.Generic;
using System.Text;
using UnityEngine;

using Unity.Robotics.Core; // TimeStamp
using RosMessageTypes.Smarc; // StringStampedMsg
using TX = VehicleComponents.Acoustics.Transceiver;
using AcousticPacket = VehicleComponents.Acoustics.AcousticPacket;
using ROS.Core;

namespace ROS.Publishers
{

    [AddComponentMenu("Smarc/ROS/AcousticReceiver_Pub")]
    [RequireComponent(typeof(TX))]
    public class AcousticReceiver_Pub : ROSPublisher<StringStampedMsg>
    {
        // Arrivals waiting for the next publish, every path as before (echoes included).
        readonly Queue<AcousticPacket> arrivals = new Queue<AcousticPacket>();
        // StartROS, and so InitPublisher, runs on every OnEnable; subscribe once, as ROSPublisher registers once.
        bool subscribed = false;

        protected override void InitPublisher()
        {
            if(subscribed) return;
            GetComponent<TX>().PacketArrived += arrivals.Enqueue;
            subscribed = true;
        }

        protected override void UpdateMessage()
        {
            if(arrivals.Count == 0) return;
            AcousticPacket packet = arrivals.Dequeue();
            // This bridge carries ROS strings both ways, so UTF-8 round-trips them exactly.
            // Binary modem bytes would not survive it; the succorfish modem component replaces this bridge.
            ROSMsg.data = Encoding.UTF8.GetString(packet.Data);
            ROSMsg.time_sent = new TimeStamp(packet.TimeSent);
            ROSMsg.time_received = new TimeStamp(packet.TimeReceived);
        }   
    }
}
