using System.Collections.Generic;
using RosMessageTypes.Geometry;
using RosMessageTypes.Std;
using RosMessageTypes.Tf2;
using Unity.Robotics.Core;
using Unity.Robotics.ROSTCPConnector.ROSGeometry;
using UnityEngine;
using ROS.Core;
using ROS.Publishers.GroundTruth;

namespace ROS.Publishers
{
    [AddComponentMenu("Smarc/ROS/TF_Pub")]
    public class ROSTransformTreePublisher : ROSPublisher<TFMessageMsg>
    {
        [Header("TF Tree Publisher")]
        [Tooltip("Frame between unity_origin and <robot_name>/odom. If empty, map == odom.")]
        public Transform MapFrameTransform;
        [Tooltip("Adds a prefix to all TF frames published by this publisher, except unity_origin.")]
        public string tf_prefix = "";
        [Tooltip("Publish without any connection to the world frames. This is useful when you want to publish _just this bit_ of the TF independently of its global position.")]
        public bool OnlyRelative = false;
        // ROSBehaviour prefixes a relative topic with the robot name in OnEnable, so the
        // prefab value smarc/odom is /<robot>/smarc/odom once the publisher is running.
        const string SmarcOdomTopic = "smarc/odom";
        [Tooltip("The smarc/odom publisher. When its noise box is on, map → odom follows that unity_origin pose. Empty binds the one smarc/odom publisher on this robot.")]
        [SerializeField]
        internal GT_Odom_Pub smarcOdom;

        TransformTreeNode BaseLinkTreeNode;
        GameObject BaseLinkGO;
        GameObject OdomLinkGO;
        TransformStampedMsg unityToMap;
        TransformStampedMsg mapToOdom;
        Vector3Msg startupMapToOdomT;
        QuaternionMsg startupMapToOdomR;

        List<TransformStampedMsg> staticTFs = new List<TransformStampedMsg>();

        void OnValidate()
        {
            if (frequency > 1f / Time.fixedDeltaTime)
            {
                Debug.LogWarning($"TF Publisher update frequency set to {frequency}Hz but Unity updates physics at {1f / Time.fixedDeltaTime}Hz. Setting to Unity's fixedDeltaTime!");
                frequency = 1f / Time.fixedDeltaTime;
            }

            if (topic != "/tf")
            {
                Debug.LogWarning($"TF Publisher topic set to {topic} but should be /tf. Setting to /tf!");
                topic = "/tf";
            }
        }

        protected override void InitPublisher()
        {
            // we need map(ENU) -> odom(ENU) -> base_link(ENU) -> children(FLU)
            // if this is not a robot, or doesnt have a base_link, we assume _this object_
            // will work as whatever is missing...
            if (!GetRobotGO(out OdomLinkGO))
            {
                OdomLinkGO = transform.gameObject;
            }
            if (GetBaseLink(out var baseLink))
            {
                BaseLinkGO = baseLink.gameObject;
                BaseLinkTreeNode = new TransformTreeNode(BaseLinkGO);
            }
            else
            {
                BaseLinkTreeNode = new TransformTreeNode(transform.gameObject);
            }

            // use top-level parent as the namespace for this tf tree if there is no robot name
            if (robot_name == "")
            {
                Transform topParent = transform;
                while (topParent.parent != null)
                {
                    topParent = topParent.parent;
                }
                robot_name = topParent.name;
            }

            staticTFs.Clear();
            if(!OnlyRelative) PopulateStaticFrames(staticTFs);
            BindOdom(OdomLinkGO);
        }

        internal void BindOdom(GameObject robot)
        {
            if (smarcOdom != null || OnlyRelative || robot == null) return;
            GT_Odom_Pub found = null;
            foreach (var pub in robot.GetComponentsInChildren<GT_Odom_Pub>(true))
            {
                if (!IsSmarcOdom(pub.topic)) continue;
                if (found != null)
                {
                    Debug.LogError($"[{name}] More than one {SmarcOdomTopic} publisher. Assign smarcOdom.");
                    return;
                }
                found = pub;
            }
            smarcOdom = found;
        }

        static bool IsSmarcOdom(string topic)
        {
            return topic == SmarcOdomTopic || (topic != null && topic.EndsWith("/" + SmarcOdomTopic));
        }

        static void PopulateChildrenTFList(List<TransformStampedMsg> tfList, TransformTreeNode tfNode)
        {
            // TODO: Some of this could be done once and cached rather than doing from scratch every time
            // Only generate transform messages from the children, because This node will be parented to the global frame
            foreach (var childTf in tfNode.Children)
            {
                tfList.Add(TransformTreeNode.ToTransformStamped(childTf));

                if (!childTf.IsALeafNode)
                {
                    PopulateChildrenTFList(tfList, childTf);
                }
            }
        }


        void PopulateStaticFrames(List<TransformStampedMsg> tfMessageList)
        {
            // we want globally oriented transforms to be the first in the list.
            // map -> odom and odom -> base_link
            // map frame in unity is the unity origin, so we want a 0-transform for that
            // odom frame is cached in StartROS, it is the position of the robot at game start
            // we want the transform from base_link to odom

            // The tree should look like this:
            // |--------------- STATIC FRAMES ------------------------------------------------------------||------ very dynamic ---------||--- mixed ----|
            // utm -(0)-> utm_ZONE_BAND -(cached)-> unity_origin -(cached)-> VEHICLE/map -(startup, solved while smarc/odom noise is on)-> VEHICLE/odom -(dynamic)-> VEHICLE/base_link -> children...

            var unityToMapMsg = new TransformMsg();
            var mapToOdomMsg = new TransformMsg();

            if (MapFrameTransform == null) MapFrameTransform = OdomLinkGO.transform;

            unityToMapMsg.translation = MapFrameTransform.To<ENU>().translation;
            unityToMapMsg.rotation = MapFrameTransform.To<FLU>().rotation;

            Vector3 mapToOdomTransform = MapFrameTransform.InverseTransformPoint(OdomLinkGO.transform.position);
            var mapToOdomPos = ENU.ConvertFromRUF(mapToOdomTransform);
            mapToOdomMsg.translation = new Vector3Msg(
                mapToOdomPos.x,
                mapToOdomPos.y,
                mapToOdomPos.z);
            var mapToOdomOri = FLU.ConvertFromRUF(Quaternion.Inverse(MapFrameTransform.rotation) * OdomLinkGO.transform.rotation);
            mapToOdomMsg.rotation = new QuaternionMsg(
                mapToOdomOri.x,
                mapToOdomOri.y,
                mapToOdomOri.z,
                mapToOdomOri.w);

            unityToMap = new TransformStampedMsg(
                new HeaderMsg(new TimeStamp(Clock.time), "unity_origin"),
                $"{tf_prefix}{robot_name}/map",
                unityToMapMsg);

            mapToOdom = new TransformStampedMsg(
                new HeaderMsg(new TimeStamp(Clock.time), $"{tf_prefix}{robot_name}/map"),
                $"{tf_prefix}{robot_name}/odom",
                mapToOdomMsg);
            startupMapToOdomT = mapToOdomMsg.translation;
            startupMapToOdomR = mapToOdomMsg.rotation;

            tfMessageList.Add(unityToMap);
            tfMessageList.Add(mapToOdom);
        }

        protected override void UpdateMessage()
        {
            // The tree should look like this:
            // |--------------- STATIC FRAMES ------------------------------------------------------------||------ very dynamic ---------||--- mixed ----|
            // utm -(0)-> utm_ZONE_BAND -(cached)-> unity_origin -(cached)-> VEHICLE/map -(startup, solved while smarc/odom noise is on)-> VEHICLE/odom -(dynamic)-> VEHICLE/base_link -> children...

            var tfMessageList = new List<TransformStampedMsg>();

            
            if(!OnlyRelative)
            {
                // odom -> base_link first, unless just doing relative, then no odom exists.
                // This edge stays the true motion. A GNSS error is applied on map -> odom.
                OdomToBase(out Vector3 odomToBaseT, out Quaternion odomToBaseR);
                var odomToBaseLinkTFMSG = new TransformMsg
                {
                    translation = new Vector3Msg(odomToBaseT.x, odomToBaseT.y, odomToBaseT.z),
                    rotation = new QuaternionMsg(odomToBaseR.x, odomToBaseR.y, odomToBaseR.z, odomToBaseR.w)
                };
                var odomToBaseLink = new TransformStampedMsg(
                    new HeaderMsg(new TimeStamp(Clock.time), "odom"),
                    BaseLinkTreeNode.name,
                    odomToBaseLinkTFMSG);

                tfMessageList.Add(odomToBaseLink);
                UpdateMapOdom(odomToBaseT, odomToBaseR);
            }

            // base_link -> children next
            try
            {
                PopulateChildrenTFList(tfMessageList, BaseLinkTreeNode);
            }
            catch (MissingReferenceException)
            {
                // If the object tree was modified after the TF Tree was built
                // such as deleting a child object, this will throw an exception
                // So we need to re-build the TF tree and skip the publish.
                Debug.Log($"[{transform.name}] TF Tree was modified, re-building.");
                BaseLinkTreeNode = new TransformTreeNode(BaseLinkGO);
                return;
            }

            // prefix all frames with the robot name to create a namespace
            foreach (TransformStampedMsg msg in tfMessageList)
            {
                msg.header.frame_id = $"{tf_prefix}{robot_name}/{msg.header.frame_id}";
                msg.child_frame_id = $"{tf_prefix}{robot_name}/{msg.child_frame_id}";
            }

            // refresh the times of the static frames
            foreach (TransformStampedMsg staticTF in staticTFs)
            {
                staticTF.header.stamp = new TimeStamp(Clock.time);
            }
            // finally add the static frames last so they are not namespaced
            tfMessageList.AddRange(staticTFs);

            ROSMsg = new TFMessageMsg(tfMessageList.ToArray());
        }

        public void SetBaseLinkName(string name)
        {
            robot_name = name;
        }

        void OdomToBase(out Vector3 translation, out Quaternion rotation)
        {
            var odomPos = OdomLinkGO.transform.InverseTransformPoint(BaseLinkTreeNode.Transform.position);
            var odomOri = Quaternion.Inverse(OdomLinkGO.transform.rotation) * BaseLinkTreeNode.Transform.rotation;
            var rosOdomPos = ENU.ConvertFromRUF(odomPos);
            var rosOdomOri = ENU.ConvertFromRUF(odomOri);
            translation = new Vector3(rosOdomPos.x, rosOdomPos.y, rosOdomPos.z);
            rotation = new Quaternion(rosOdomOri.x, rosOdomOri.y, rosOdomOri.z, rosOdomOri.w);
        }

        void UpdateMapOdom(Vector3 odomToBaseT, Quaternion odomToBaseR)
        {
            if (mapToOdom == null) return;
            // A disabled publisher is not publishing that pose. Do not step its walk from here.
            if (smarcOdom == null || !smarcOdom.isActiveAndEnabled || !smarcOdom.addNoise
                || !smarcOdom.EnuPoseAt(Clock.time, out Vector3<ENU> reported, out Quaternion<ENU> reportedR))
            {
                mapToOdom.transform.translation = startupMapToOdomT;
                mapToOdom.transform.rotation = startupMapToOdomR;
                return;
            }
            var unityToMapT = new Vector3(
                (float)unityToMap.transform.translation.x,
                (float)unityToMap.transform.translation.y,
                (float)unityToMap.transform.translation.z);
            var unityToMapR = new Quaternion(
                (float)unityToMap.transform.rotation.x,
                (float)unityToMap.transform.rotation.y,
                (float)unityToMap.transform.rotation.z,
                (float)unityToMap.transform.rotation.w);
            MapToOdom(
                unityToMapT,
                unityToMapR,
                odomToBaseT,
                odomToBaseR,
                new Vector3(reported.x, reported.y, reported.z),
                new Quaternion(reportedR.x, reportedR.y, reportedR.z, reportedR.w),
                out Vector3 mapToOdomT,
                out Quaternion mapToOdomR);
            mapToOdom.transform.translation = new Vector3Msg(mapToOdomT.x, mapToOdomT.y, mapToOdomT.z);
            mapToOdom.transform.rotation = new QuaternionMsg(mapToOdomR.x, mapToOdomR.y, mapToOdomR.z, mapToOdomR.w);
        }

        // Reported is base_link in unity_origin. unity→map's rotation is the FLU quaternion
        // this publisher already writes, and odom→base_link is ENU. A consumer multiplies
        // those, and with no error that product is already the ENU pose. The translation
        // here cancels the arc of putting the heading error on the vehicle rather than
        // on the odom origin, which is where the robot started.
        internal static void MapToOdom(
            Vector3 unityToMapTranslation,
            Quaternion unityToMapRotation,
            Vector3 odomToBaseTranslation,
            Quaternion odomToBaseRotation,
            Vector3 reportedTranslation,
            Quaternion reportedRotation,
            out Vector3 mapToOdomTranslation,
            out Quaternion mapToOdomRotation)
        {
            mapToOdomRotation = Quaternion.Inverse(unityToMapRotation)
                * reportedRotation
                * Quaternion.Inverse(odomToBaseRotation);
            Vector3 inMap = Quaternion.Inverse(unityToMapRotation) * (reportedTranslation - unityToMapTranslation);
            mapToOdomTranslation = inMap - mapToOdomRotation * odomToBaseTranslation;
        }

    }
}
