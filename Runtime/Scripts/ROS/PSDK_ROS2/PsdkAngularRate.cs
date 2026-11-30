using Force;
using ROS.Core;
using RosMessageTypes.Geometry;
using Unity.Robotics.Core;
using Unity.Robotics.ROSTCPConnector.ROSGeometry;
using UnityEngine;


namespace M350.PSDK_ROS2
{
    [AddComponentMenu("Smarc/PSDK_ROS/PsdkAngularRate")]
    public class PsdkAngularRate : ROSPublisher<Vector3StampedMsg>
    {
        MixedBody body;

        protected override void InitPublisher()
        {
            GetMixedBody(out body);
        }
        protected override void UpdateMessage()
        {
            ROSMsg.vector = (-body.angularVelocity).To<ENU>();
            ROSMsg.header.frame_id = "psdk_map_enu";
            ROSMsg.header.stamp = new TimeStamp(Clock.time);
        }
    }
}