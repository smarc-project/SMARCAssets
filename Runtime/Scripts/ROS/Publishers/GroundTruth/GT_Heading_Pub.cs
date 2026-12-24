using UnityEngine;
using ROS.Core;
using RosMessageTypes.Std;
using Utils = DefaultNamespace.Utils;
using GeoRef;


namespace ROS.Publishers.GroundTruth
{
    [AddComponentMenu("Smarc/ROS/GT_Heading_Pub")]
    class GT_Heading_Pub : ROSPublisher<Float32Msg>
    {
        Transform base_link;
        GlobalReferencePoint globalReferencePoint;
        protected override void InitPublisher()
        {
            GetBaseLink(out base_link);
            globalReferencePoint = FindFirstObjectByType<GlobalReferencePoint>();
            if (globalReferencePoint == null)
                Debug.LogWarning("No GlobalReferencePoint in the scene, heading is published from Unity +Z.");
        }
            

        protected override void UpdateMessage()
        {
            var convergence = Utils.MeridianConvergenceAt(globalReferencePoint, base_link.position);
            ROSMsg.data = Utils.CompassDegrees(base_link.forward, convergence);
        }
    }
}
