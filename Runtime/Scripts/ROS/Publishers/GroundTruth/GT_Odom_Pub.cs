using UnityEngine;
using Unity.Robotics.Core;
using ROS.Core;
using Force;
using RosMessageTypes.Nav;
using Unity.Robotics.ROSTCPConnector.ROSGeometry;
using NormalDistribution = DefaultNamespace.NormalDistribution;


namespace ROS.Publishers.GroundTruth
{
    // How good a surface GNSS fix this publisher should look like. Exact is the
    // true pose. Custom keeps whatever sigmas are typed below. The others fill
    // those sigmas from the presets, which are 1-sigma per axis.
    enum GnssFix
    {
        Exact,
        Gps,
        Sbas,
        RtkFloat,
        RtkFixed,
        Custom,
    }

    [AddComponentMenu("Smarc/ROS/GT_Odom_Pub")]
    class GT_Odom_Pub : ROSPublisher<OdometryMsg>
    {
        // Consumers read a zero diagonal as "accuracy unknown". odom_gt leaves the
        // box unticked. A vehicle's smarc/odom ticks it and picks a fix.
        [Header("Covariance")]
        [Tooltip("Write the sigmas below into the odometry covariance. Unticked, the diagonal stays zero, which readers treat as unknown.")]
        public bool reportCovariance;

        [Tooltip("Exact publishes the true pose. Custom uses the numbers below. The other fixes fill those numbers from a surface-GNSS preset.")]
        public GnssFix fix = GnssFix.Exact;

        [Header("Noise")]
        [Tooltip("Add a slowly wandering error of the size claimed above. Unticked, the pose stays the truth even when a covariance is reported.")]
        public bool addNoise;
        [Tooltip("How long a position error takes to forget itself, in seconds. GNSS error stays put for tens of seconds; it is not a new draw every frame.")]
        [Min(0.1f)]
        public float correlationTime_s = 30f;

        [Header("Sigmas (1-sigma). A preset overwrites these; Custom keeps edits.")]
        [Tooltip("Horizontal position, metres, on x and on y.")]
        [Min(0f)]
        public float horizontalSigma_m;
        [Tooltip("Vertical position, metres.")]
        [Min(0f)]
        public float verticalSigma_m;
        [Tooltip("Orientation, radians, on roll, pitch and yaw.")]
        [Min(0f)]
        public float orientationSigma_rad;
        [Tooltip("Linear velocity, m/s, on x, y and z.")]
        [Min(0f)]
        public float linearVelocitySigma_mps;
        [Tooltip("Angular velocity, rad/s, on x, y and z.")]
        [Min(0f)]
        public float angularVelocitySigma_radps;

        // Surface GNSS, open sky, one standard deviation per axis. Not a receiver's
        // reported hAcc: a float fix can claim a decimetre while sitting metres off.
        // GPS: a few metres (a 2004 kinematic standalone run was about 3 m per axis;
        // a modern multi-constellation fix is a bit tighter, taken here as 2.5 m).
        // SBAS: ESA quotes below 1 m; the same campaign's EGNOS run was 0.4–0.6 m
        // horizontal and 1.2 m vertical.
        // RTK float: an EGNOS note bounds the horizontal error by 1.5 m far from the
        // base. A stick here sat 2 m off its fixed fix while reporting 0.1 m.
        // RTK fixed: centimetres (about 2 cm horizontal, 3 cm vertical).
        static readonly FixSigmas GpsSigmas = new FixSigmas(2.5f, 4f, 0.05f, 0.3f, 0.02f);
        static readonly FixSigmas SbasSigmas = new FixSigmas(0.7f, 1.2f, 0.02f, 0.1f, 0.01f);
        static readonly FixSigmas RtkFloatSigmas = new FixSigmas(1.5f, 2f, 0.02f, 0.1f, 0.01f);
        static readonly FixSigmas RtkFixedSigmas = new FixSigmas(0.02f, 0.03f, 0.005f, 0.03f, 0.005f);

        MixedBody body;
        Vector3 positionErrorM;
        Vector3 orientationErrorRad;
        double noiseTimeS = double.NaN;
        bool noiseSeeded;
        GnssFix noiseFix;
        readonly NormalDistribution unitGaussian = new NormalDistribution(0.0, 1.0);
        // One sample of the published pose per sim time. The transform tree reads it too.
        double posedAtS = double.NaN;
        bool posedNoise;
        GnssFix posedFix;
        Vector3<ENU> posedPosition;
        Quaternion<ENU> posedOrientation;

        void OnValidate()
        {
            // The dropdown shows its numbers in the fields, including during play.
            ApplyFix();
        }

        protected override void InitPublisher()
        {
            if (!EnsureBody()) return;
            GetRobotGO(out var robotGO);
            ROSMsg.header.frame_id = "unity_origin";
            ROSMsg.child_frame_id = $"{robotGO.name}/base_link";
        }

        bool EnsureBody()
        {
            if (body != null && body.isValid) return true;
            if (!GetBaseLink(out var base_link)) return false;
            var base_link_ab = base_link.GetComponent<ArticulationBody>();
            var base_link_rb = base_link.GetComponent<Rigidbody>();
            body = new MixedBody(base_link_ab, base_link_rb);
            if (!body.isValid)
            {
                Debug.LogError("Base link doesnt have a valid Rigidbody or ArticulationBody.");
                enabled = false;
                return false;
            }
            return true;
        }

        // base_link in unity_origin, the pose this publisher writes. A second call at the
        // same sim time returns that sample, so the transform tree cannot step the walk again.
        internal bool EnuPoseAt(double nowS, out Vector3<ENU> position, out Quaternion<ENU> orientation)
        {
            if (nowS == posedAtS && addNoise == posedNoise && fix == posedFix)
            {
                position = posedPosition;
                orientation = posedOrientation;
                return true;
            }
            if (!EnsureBody())
            {
                position = default;
                orientation = new Quaternion<ENU>(0f, 0f, 0f, 1f);
                return false;
            }
            ApplyFix();
            position = body.position.To<ENU>();
            orientation = body.rotation.To<ENU>();
            if (addNoise)
            {
                StepNoise(nowS);
                position.x += positionErrorM.x;
                position.y += positionErrorM.y;
                position.z += positionErrorM.z;
                // The error is already in the pose frame (ENU). Left-multiply it there.
                // A Unity Euler converted with To<ENU>() would remap those axes.
                orientation = EnuRotation(orientationErrorRad) * orientation;
            }
            else
            {
                positionErrorM = Vector3.zero;
                orientationErrorRad = Vector3.zero;
                noiseTimeS = double.NaN;
                noiseSeeded = false;
            }
            posedAtS = nowS;
            posedNoise = addNoise;
            posedFix = fix;
            posedPosition = position;
            posedOrientation = orientation;
            return true;
        }

        protected override void UpdateMessage()
        {
            if (!EnuPoseAt(Clock.time, out Vector3<ENU> position, out Quaternion<ENU> orientation)) return;
            ROSMsg.header.stamp = new TimeStamp(Clock.time);
            ROSMsg.pose.pose.position = position;
            ROSMsg.pose.pose.orientation = orientation;

            ROSMsg.twist.twist.linear = body.localVelocity.To<FLU>();
            var anvel = body.transform.InverseTransformVector(body.angularVelocity);
            ROSMsg.twist.twist.angular = -anvel.To<FLU>();

            FillCovarianceDiagonals(ROSMsg);
        }

        // Writes the claimed variances, or zeros when the covariance box is unticked.
        // Pose and twist are row-major 6x6 over (x, y, z, rot x, rot y, rot z).
        internal void FillCovarianceDiagonals(OdometryMsg odom)
        {
            ApplyFix();
            if (!reportCovariance)
            {
                SetDiagonal(odom.pose.covariance, 0f, 0f, 0f, 0f);
                SetDiagonal(odom.twist.covariance, 0f, 0f, 0f, 0f);
                return;
            }
            SetDiagonal(odom.pose.covariance, horizontalSigma_m, horizontalSigma_m, verticalSigma_m, orientationSigma_rad);
            SetDiagonal(odom.twist.covariance, linearVelocitySigma_mps, linearVelocitySigma_mps, linearVelocitySigma_mps, angularVelocitySigma_radps);
        }

        // A rotation vector already in ENU, as a unit quaternion in that frame.
        internal static Quaternion<ENU> EnuRotation(Vector3 radians)
        {
            float angle = radians.magnitude;
            if (angle < 1e-8f)
                return new Quaternion<ENU>(0f, 0f, 0f, 1f);
            float half = Mathf.Sin(angle * 0.5f) / angle;
            return new Quaternion<ENU>(radians.x * half, radians.y * half, radians.z * half, Mathf.Cos(angle * 0.5f));
        }

        // One step of a Gauss-Markov error: it settles at `sigma` and forgets itself over `tauS`.
        internal static float GaussMarkovStep(float state, float sigma, float tauS, float dtS, float unitGaussian)
        {
            if (sigma <= 0f) return 0f;
            if (tauS <= 0f) return sigma * unitGaussian;
            // A stalled clock keeps the error. A new draw is the caller's job.
            if (dtS <= 0f) return state;
            float keep = Mathf.Exp(-dtS / tauS);
            return keep * state + sigma * Mathf.Sqrt(1f - keep * keep) * unitGaussian;
        }

        void ApplyFix()
        {
            if (fix == GnssFix.Custom) return;
            FixSigmas preset = fix switch
            {
                GnssFix.Gps => GpsSigmas,
                GnssFix.Sbas => SbasSigmas,
                GnssFix.RtkFloat => RtkFloatSigmas,
                GnssFix.RtkFixed => RtkFixedSigmas,
                _ => default,
            };
            horizontalSigma_m = preset.HorizontalM;
            verticalSigma_m = preset.VerticalM;
            orientationSigma_rad = preset.OrientationRad;
            linearVelocitySigma_mps = preset.LinearVelocityMps;
            angularVelocitySigma_radps = preset.AngularVelocityRadps;
        }

        void StepNoise(double nowS)
        {
            float dt = double.IsNaN(noiseTimeS) ? 0f : Mathf.Max(0f, (float)(nowS - noiseTimeS));
            noiseTimeS = nowS;
            // A new fix starts from its own error. The covariance has already snapped to the new sigma.
            if (fix != noiseFix)
            {
                noiseSeeded = false;
                noiseFix = fix;
            }
            if (!noiseSeeded)
            {
                positionErrorM = new Vector3(
                    horizontalSigma_m * UnitGaussian(), horizontalSigma_m * UnitGaussian(), verticalSigma_m * UnitGaussian());
                orientationErrorRad = orientationSigma_rad * new Vector3(UnitGaussian(), UnitGaussian(), UnitGaussian());
                noiseSeeded = true;
                return;
            }
            // A stalled clock keeps the error it already has.
            if (dt <= 0f) return;
            positionErrorM = new Vector3(
                GaussMarkovStep(positionErrorM.x, horizontalSigma_m, correlationTime_s, dt, UnitGaussian()),
                GaussMarkovStep(positionErrorM.y, horizontalSigma_m, correlationTime_s, dt, UnitGaussian()),
                GaussMarkovStep(positionErrorM.z, verticalSigma_m, correlationTime_s, dt, UnitGaussian()));
            orientationErrorRad = new Vector3(
                GaussMarkovStep(orientationErrorRad.x, orientationSigma_rad, correlationTime_s, dt, UnitGaussian()),
                GaussMarkovStep(orientationErrorRad.y, orientationSigma_rad, correlationTime_s, dt, UnitGaussian()),
                GaussMarkovStep(orientationErrorRad.z, orientationSigma_rad, correlationTime_s, dt, UnitGaussian()));
        }

        float UnitGaussian()
        {
            return (float)unitGaussian.Sample();
        }

        static void SetDiagonal(double[] covariance, float xSigma, float ySigma, float zSigma, float angularSigma)
        {
            for (int i = 0; i < covariance.Length; i++) covariance[i] = 0.0;
            covariance[0] = (double)xSigma * xSigma;
            covariance[7] = (double)ySigma * ySigma;
            covariance[14] = (double)zSigma * zSigma;
            double angularVariance = (double)angularSigma * angularSigma;
            covariance[21] = angularVariance;
            covariance[28] = angularVariance;
            covariance[35] = angularVariance;
        }

        readonly struct FixSigmas
        {
            public readonly float HorizontalM;
            public readonly float VerticalM;
            public readonly float OrientationRad;
            public readonly float LinearVelocityMps;
            public readonly float AngularVelocityRadps;

            public FixSigmas(float horizontalM, float verticalM, float orientationRad, float linearVelocityMps, float angularVelocityRadps)
            {
                HorizontalM = horizontalM;
                VerticalM = verticalM;
                OrientationRad = orientationRad;
                LinearVelocityMps = linearVelocityMps;
                AngularVelocityRadps = angularVelocityRadps;
            }
        }
    }
}
