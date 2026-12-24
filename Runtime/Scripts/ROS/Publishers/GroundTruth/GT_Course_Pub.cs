using UnityEngine;
using ROS.Core;
using RosMessageTypes.Std;
using Force;
using Utils = DefaultNamespace.Utils;
using GeoRef;


namespace ROS.Publishers.GroundTruth
{
    [AddComponentMenu("Smarc/ROS/GT_Course_Pub")]
    class GT_Course_Pub : ROSPublisher<Float32Msg>
    {
        MixedBody body;
        Transform base_link;
        GlobalReferencePoint globalReferencePoint;


        protected override void InitPublisher()
        {
            globalReferencePoint = FindFirstObjectByType<GlobalReferencePoint>();
            if (globalReferencePoint == null)
                Debug.LogWarning("No GlobalReferencePoint in the scene, course is published from Unity +Z.");
            if (GetBaseLink(out base_link))
            {
                var base_link_ab = base_link.GetComponent<ArticulationBody>();
                var base_link_rb = base_link.GetComponent<Rigidbody>();
                body = new MixedBody(base_link_ab, base_link_rb);
                if (!body.isValid)
                {
                    Debug.LogError("Base link doesnt have a valid Rigidbody or ArticulationBody.");
                    enabled = false;
                    return;
                }
            }
        }

        protected override void UpdateMessage()
        {
            var convergence = Utils.MeridianConvergenceAt(globalReferencePoint, body.position);
            ROSMsg.data = Utils.CourseDegrees(body.velocity, base_link.forward, convergence);
        }
    }
}
