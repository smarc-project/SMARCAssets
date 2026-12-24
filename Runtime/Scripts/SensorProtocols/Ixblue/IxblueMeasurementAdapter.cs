using System;
using UnityEngine;
using Unity.Robotics.ROSTCPConnector.ROSGeometry;
using VehicleComponents.Sensors;
using GeoRef;
using Utils = DefaultNamespace.Utils;

namespace SensorProtocols.Ixblue
{
    /// <summary>
    /// Thin bridge from existing Sensor objects to protocol-specific measurements.
    /// </summary>
    [AddComponentMenu("Smarc/Sensor Protocols/iXblue Measurement Adapter")]
    public sealed class IxblueMeasurementAdapter : MonoBehaviour
    {
        [Header("SMARC sensors")]
        public IMU imu;
        public GPS gps;

        public bool HasSources => imu != null && gps != null;

        GlobalReferencePoint globalReferencePoint;

        void Awake()
        {
            globalReferencePoint = FindFirstObjectByType<GlobalReferencePoint>();
            if (globalReferencePoint == null)
                Debug.LogWarning("No GlobalReferencePoint in the scene, iXblue attitude is sent from Unity +Z.");
        }

        public IxblueSample GetSample() 
        {
          if (!HasSources)
            throw new InvalidOperationException(
                "Assign both an IMU and GPS to the iXblue measurement adapter.");

          // The INS gives its attitude from true north and +Z is grid north in a UTM scene,
          // so turn the orientation by the convergence once (+ about +Y is clockwise from above)
          // and build the quaternion, axes and heading of the packet from that.
          var position = imu.transform.position;
          float convergence = Utils.MeridianConvergenceAt(globalReferencePoint, position);
          Quaternion trueOrientation = Quaternion.AngleAxis(convergence, Vector3.up) * imu.orientation;

          // Convert orientation to ROS FLU convention.
          var quaternion = trueOrientation.To<FLU>();

          // Calculate maritime heading, roll and pitch.
          Vector3 forward = trueOrientation * Vector3.forward;
          Vector3 left = trueOrientation * Vector3.left;
          Vector3 up = trueOrientation * Vector3.up;

          float heading = Utils.CompassDegrees(forward, 0);

          float horizontalForward = Mathf.Sqrt(forward.x * forward.x + forward.z * forward.z);

          return new IxblueSample 
          {
            // Position.
            Latitude = gps.lat,
            Longitude = NormalizeLongitude(gps.lon),
            Altitude = (float)gps.alt,

            // Attitude.
            Heading = heading,
            Roll = Mathf.Atan2(left.y, up.y) * Mathf.Rad2Deg,
            Pitch = Mathf.Atan2(-forward.y, horizontalForward) * Mathf.Rad2Deg,

            // Quaternion.
            Q0 = -quaternion.w,
            Q1 = quaternion.x,
            Q2 = quaternion.y, Q3 = quaternion.z,

            // Motion (ROS FLU convention).
            AngularVelocity = imu.angularVelocity.To<FLU>() * Mathf.Rad2Deg,
            LinearAcceleration = imu.linearAcceleration.To<FLU>(),
            VesselVelocity = imu.localVelocity.To<FLU>()
          };
        }

        private static double NormalizeLongitude(double longitude)
        {
            return (longitude % 360.0 + 360.0) % 360.0;
        }
    }
}
