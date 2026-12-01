using UnityEngine;
using Unity.Robotics.ROSTCPConnector;
using RosMessageTypes.Sensor;

public class DumpVesselSubscriber : MonoBehaviour
{
    public bool JointChengeSw;
    public bool ViaDB;
    private ROSConnection ros;
    [Header("Topic names")]
    public string VesselSubscriberTopicName = "dump/cmd";
    public string ViaDBVesselSubscriberTopicName = "dump/cmd/db";
    private string SubscriberTopicName;
  //  public ArticulationBody dump_joint;
    public enum JointOption { VesselOnly, SwingAndVessel}
    public JointOption JointSelection;
    public float AngleOfSwing;
    public float AngleOfVessel;
    public int SwingNumber;
    public int VesselNumber;
    public enum SwingPN {Positive, Negative}
    public SwingPN SwingDirection;
    public enum VesselPN {Positive, Negative}
    public VesselPN VesselDirection;
    GameObject RootObject;
    [Header("Objects")]
    public GameObject SwingObject;
    public GameObject VesselObject;
    int SwingInverter = 1;
    int VesselInverter = 1;

    [Tooltip("未使用（旧実装の名残）。回転は親に対するローカル回転で適用する")]
    public bool AddOrRemove;
    private ModeSelector mode;

    // 起動時のローカル回転（関節角0のときの姿勢）
    private Quaternion swingInitialLocalRotation = Quaternion.identity;
    private Quaternion vesselInitialLocalRotation = Quaternion.identity;

    // Start is called before the first frame update
    void Start()
    {
        ros = ROSConnection.GetOrCreateInstance();
        RootObject = this.gameObject;

        if (ViaDB == true)
        {
            SubscriberTopicName = ViaDBVesselSubscriberTopicName;
        }
        else if (ViaDB == false)
        {
            SubscriberTopicName = VesselSubscriberTopicName;
        }
        ros.Subscribe<JointStateMsg>(SubscriberTopicName, ExecuteVesselControl);
        mode = FindObjectOfType<ModeSelector>();

        if (SwingObject != null) swingInitialLocalRotation = SwingObject.transform.localRotation;
        if (VesselObject != null) vesselInitialLocalRotation = VesselObject.transform.localRotation;
    }

    // Update is called once per frame
    void Update()
    {

    }

    void ExecuteVesselControl(JointStateMsg msg)
    {
        if (JointChengeSw && (mode.WhichMode == ModeSelector.ModeOption.PlayMode || mode.WhichMode == ModeSelector.ModeOption.PreviewAndPlay) && msg.position.Length > 1)
        {
            SwingInverter = (SwingDirection == SwingPN.Negative) ? -1 : 1;
            VesselInverter = (VesselDirection == VesselPN.Negative) ? -1 : 1;

            // 車体（ルート）の姿勢には依存させず、親リンクに対するローカル回転として関節角を適用する。
            // 旧実装は ワールド回転 = Root * Euler(Root.x, swing, Root.z) としていたため、
            // 地形に沿って傾いた際にピッチ/ロールが二重にかかり、AddOrRemove=false では
            // 車体のヨーが逆向きに掛かって、swing=0 でも y 軸まわりに回って見えていた。
            if (JointSelection == JointOption.SwingAndVessel)
            {
                AngleOfSwing = (float)msg.position[SwingNumber] * Mathf.Rad2Deg * SwingInverter;
                AngleOfVessel = -(float)msg.position[VesselNumber] * Mathf.Rad2Deg * VesselInverter;

                Quaternion swingRot = Quaternion.Euler(0f, AngleOfSwing, 0f);
                SwingObject.transform.localRotation = swingInitialLocalRotation * swingRot;

                if (VesselObject.transform.IsChildOf(SwingObject.transform))
                {
                    // vessel が swing の子なら、swing の回転は親から継承される
                    VesselObject.transform.localRotation = vesselInitialLocalRotation * Quaternion.Euler(AngleOfVessel, 0f, 0f);
                }
                else
                {
                    VesselObject.transform.localRotation = vesselInitialLocalRotation * swingRot * Quaternion.Euler(AngleOfVessel, 0f, 0f);
                }
            }
            else if (JointSelection == JointOption.VesselOnly)
            {
                AngleOfVessel = -(float)msg.position[VesselNumber] * Mathf.Rad2Deg * VesselInverter;
                VesselObject.transform.localRotation = vesselInitialLocalRotation * Quaternion.Euler(AngleOfVessel, 0f, 0f);
            }
            
        }
        else
        {
            // Debug.LogWarning("Received position array does not have enough elements");
        }
    }
}
