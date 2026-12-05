using UnityEngine;
using SensorLoadCells3D = VehicleComponents.Sensors.LoadCells3D;
using ROS.Core;
using RosMessageTypes.Std;

namespace ROS.Publishers
{
    [AddComponentMenu("Smarc/ROS/LoadCells3D_Pub")]  
    [RequireComponent(typeof(SensorLoadCells3D))]
    class LoadCells3D_Pub : ROSSensorPublisher<Float32Msg, SensorLoadCells3D>
    {
        [SerializeField, Tooltip("Index of the load cell to publish. 0-2 for 3 load cells, 0-3 for 4 load cells."), Range(0, 3)]
        private int index=0;
        protected override void InitPublisher()
        {
            // disable if the index is out of range
            if (index == 3 && DataSource.loadCell4 == null) enabled = false;
        }
        protected override void UpdateMessage()
        {
            if (index >= DataSource.LoadCellReadings.Length) return;
            ROSMsg.data = DataSource.LoadCellReadings[index];
        }
    }
}
