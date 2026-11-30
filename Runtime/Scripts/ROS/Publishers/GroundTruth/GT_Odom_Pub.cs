using UnityEngine;
using Unity.Robotics.Core;
using ROS.Core;
using Force;
using RosMessageTypes.Nav;
using Unity.Robotics.ROSTCPConnector.ROSGeometry;


namespace ROS.Publishers.GroundTruth
{
    [AddComponentMenu("Smarc/ROS/GT_Odom_Pub")]
    class GT_Odom_Pub : ROSPublisher<OdometryMsg>
    {
        // Consumers read the covariance as how far to trust the pose, and an all-zero diagonal
        // means unknown to them. odom_gt is the exact state for debugging and claims no accuracy,
        // so it keeps the defaults of 0. The vehicle prefabs that publish smarc/odom claim an
        // RTK-fixed GNSS and a good INS; raise those, also during play, to look like a float fix.
        [Header("Claimed accuracy (1-sigma)")]
        [Tooltip("Position standard deviation in metres, on x, y and z. 0.03 is an RTK fixed GNSS; a float fix is around 0.2 to 1.")]
        [Min(0f)]
        public float positionSigma_m = 0f;
        [Tooltip("Orientation standard deviation in radians, on roll, pitch and yaw.")]
        [Min(0f)]
        public float orientationSigma_rad = 0f;
        [Tooltip("Linear velocity standard deviation in m/s, on x, y and z.")]
        [Min(0f)]
        public float linearVelocitySigma_mps = 0f;
        [Tooltip("Angular velocity standard deviation in rad/s, on x, y and z.")]
        [Min(0f)]
        public float angularVelocitySigma_radps = 0f;

        MixedBody body;

        protected override void InitPublisher()
        {
            if (GetBaseLink(out var base_link))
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

                GetRobotGO(out var robotGO);
                ROSMsg.header.frame_id = "unity_origin";
                ROSMsg.child_frame_id = $"{robotGO.name}/base_link";
            }
        }

        protected override void UpdateMessage()
        {
            ROSMsg.header.stamp = new TimeStamp(Clock.time);
            ROSMsg.pose.pose.position = body.position.To<ENU>();
            ROSMsg.pose.pose.orientation = body.rotation.To<ENU>();

            ROSMsg.twist.twist.linear = body.localVelocity.To<FLU>();
            var anvel = body.transform.InverseTransformVector(body.angularVelocity);
            ROSMsg.twist.twist.angular = -anvel.To<FLU>();

            FillCovarianceDiagonals(ROSMsg);
        }

        /// <summary>
        /// Writes the variances (sigma squared) from the inspector fields on the diagonals of the
        /// pose and twist covariances. Both are row-major 6x6 over (x, y, z, rot x, rot y, rot z),
        /// so the diagonal is every 7th element. Off-diagonals are left as they are (zero).
        /// </summary>
        internal void FillCovarianceDiagonals(OdometryMsg odom)
        {
            SetDiagonal(odom.pose.covariance, positionSigma_m, orientationSigma_rad);
            SetDiagonal(odom.twist.covariance, linearVelocitySigma_mps, angularVelocitySigma_radps);
        }

        static void SetDiagonal(double[] covariance, float linearSigma, float angularSigma)
        {
            for (int axis = 0; axis < 3; axis++)
            {
                covariance[axis * 7] = (double)linearSigma * linearSigma;
                covariance[(axis + 3) * 7] = (double)angularSigma * angularSigma;
            }
        }
    }
}
