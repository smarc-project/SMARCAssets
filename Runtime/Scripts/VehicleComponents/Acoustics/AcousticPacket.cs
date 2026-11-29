using System.Collections.Generic;
using System.Linq;

namespace VehicleComponents.Acoustics
{
    /// <summary>
    /// One arrival of one transmission at one receiver.
    /// A transmission reaches a receiver along every open path (direct, surface echo, bottom echoes),
    /// so the same TransmissionId can arrive several times; IsFirstArrival marks the earliest one.
    /// Times are sim seconds on Unity.Robotics.Core.Clock, and TimeReceived - TimeSent is the exact travel time.
    /// Data is shared between the arrivals of one transmission: do not modify it.
    /// </summary>
    public class AcousticPacket
    {
        public readonly byte[] Data;
        public readonly int TransmissionId;
        public readonly Transceiver Sender;
        public readonly double TimeSent;
        public readonly double TimeReceived;
        public readonly bool IsFirstArrival;

        public AcousticPacket(
            byte[] data,
            int transmissionId,
            Transceiver sender,
            double timeSent,
            double timeReceived,
            bool isFirstArrival)
        {
            Data = data;
            TransmissionId = transmissionId;
            Sender = sender;
            TimeSent = timeSent;
            TimeReceived = timeReceived;
            IsFirstArrival = isFirstArrival;
        }

        /// <summary>
        /// The arrivals of one transmission at one receiver, one per open path, earliest first.
        /// The caller starts their deliveries in this order, so arrivals landing in the same frame still reach
        /// listeners in arrival order. Ties keep the listed path order, and only the first of them is the first arrival.
        /// </summary>
        public static List<AcousticPacket> ArrivalsOf(
            byte[] data,
            int transmissionId,
            Transceiver sender,
            double timeSent,
            IReadOnlyList<float> pathDelaysS)
        {
            // OrderBy is a stable sort, so equal delays keep their listed order.
            var delaysInArrivalOrder = pathDelaysS.OrderBy(delay => delay).ToList();

            var arrivals = new List<AcousticPacket>(delaysInArrivalOrder.Count);
            for(int i = 0; i < delaysInArrivalOrder.Count; i++)
            {
                arrivals.Add(new AcousticPacket(
                    data,
                    transmissionId,
                    sender,
                    timeSent,
                    timeSent + delaysInArrivalOrder[i],
                    i == 0));
            }
            return arrivals;
        }
    }
}
