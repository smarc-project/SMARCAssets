using System.Collections.Generic;

namespace VehicleComponents.Acoustics
{
    /// <summary>
    /// What a modem produced for one input: frames for the host serial line and packets for the water.
    /// A host frame is one record without its trailing CRLF, the same bytes succorfish_driver puts in a SerialFrame.
    /// A packet is the opaque bytes one modem hands the acoustic medium; only another modem reads them.
    /// </summary>
    public class ModemOutput
    {
        public readonly List<byte[]> HostFrames = new List<byte[]>();
        public readonly List<byte[]> Packets = new List<byte[]>();

        public void Append(ModemOutput other)
        {
            HostFrames.AddRange(other.HostFrames);
            Packets.AddRange(other.Packets);
        }
    }

    /// <summary>
    /// A modem as the host sees it through its serial port.
    /// Times are sim seconds on one clock. Implementations read no clock themselves.
    /// </summary>
    public interface ISerialModem
    {
        /// <summary>One host command, as one SerialFrame or one String. A trailing CRLF is allowed.</summary>
        ModemOutput ReceiveCommand(double nowS, byte[] command);

        /// <summary>One packet another modem put on the water, with the medium's send and arrival times.</summary>
        ModemOutput ReceivePacket(double sentS, double receivedS, byte[] packet);

        /// <summary>Let time pass with no input. Timeouts and scheduled transmissions happen here.</summary>
        ModemOutput AdvanceTo(double nowS);
    }
}
