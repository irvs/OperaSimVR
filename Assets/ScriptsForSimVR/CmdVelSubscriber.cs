using UnityEngine;
using Unity.Robotics.ROSTCPConnector;
using RosMessageTypes.Geometry;

/// <summary>
/// 実機への速度指令 (Nav2 コントローラの出力 cmd_vel) を受け取る。
/// PoseSubscriber / PathSubscriber と同じオブジェクトに付けると、PreviewForCruise がプレビューの予測に使う。
/// 受信が途切れている間は、PreviewForCruise は位置だけによる予測に戻る。
/// </summary>
public class CmdVelSubscriber : MonoBehaviour
{
    public enum CmdVelMessageType { Twist, TwistStamped }
    [Tooltip("速度指令のROSトピック型 (Nav2 Humble までは Twist、Jazzy 以降は設定により TwistStamped)")]
    public CmdVelMessageType MsgType = CmdVelMessageType.Twist;

    [Tooltip("速度指令のROSトピック名 (例: /mst2200vdr/cmd_vel)")]
    public string SubscribeTopicName = "cmd_vel";

    [Tooltip("確認用: 最後に受信した前後方向の速度指令 (m/s, 後退は負)")]
    public float LinearX;
    [Tooltip("確認用: 最後に受信した旋回の角速度指令 (rad/s, ROS の向き: 左旋回が正)")]
    public float AngularZ;
    [Tooltip("確認用: 最後に受信した時刻 (Time.time)。一度も受信していなければ -1")]
    public float LastReceivedTime = -1f;
    [Tooltip("確認用: 受信した数")]
    public int ReceiveCount = 0;

    void Start()
    {
        if (string.IsNullOrEmpty(SubscribeTopicName)) return;
        ROSConnection ros = ROSConnection.GetOrCreateInstance();
        if (MsgType == CmdVelMessageType.Twist)
            ros.Subscribe<TwistMsg>(SubscribeTopicName, msg => Record(msg));
        else
            ros.Subscribe<TwistStampedMsg>(SubscribeTopicName, msg => Record(msg.twist));
    }

    void Record(TwistMsg twist)
    {
        LinearX = (float)twist.linear.x;
        AngularZ = (float)twist.angular.z;
        LastReceivedTime = Time.time;
        ReceiveCount++;
    }

    /// <summary>直近 timeout 秒以内に受信していれば true</summary>
    public bool IsFresh(float timeout)
    {
        return LastReceivedTime >= 0f && Time.time - LastReceivedTime <= timeout;
    }
}
