using Force;
using UnityEngine;
using RosMessageTypes.Geometry;
using Unity.Robotics.Core;
using Unity.Robotics.ROSTCPConnector.ROSGeometry;
using ROS.Core;


namespace M350.PSDK_ROS2
{
    [AddComponentMenu("Smarc/PSDK_ROS/PsdkVelocity")]
    public class PsdkVelocity : ROSPublisher<Vector3StampedMsg>
    {
        MixedBody body;

        protected override void InitPublisher()
        {
            GetMixedBody(out body);
        }
        protected override void UpdateMessage()
        {
            var velocity = body.velocity;
            ROSMsg.vector = velocity.To<ENU>();
            ROSMsg.header.frame_id = "psdk_map_enu";
            ROSMsg.header.stamp = new TimeStamp(Clock.time);
        }



    }
}