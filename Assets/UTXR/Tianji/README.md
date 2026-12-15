# Tianji 接入测试模块

## Luna 1.1.7.7 / VLA Host

在测试场景中添加一个 `Tianji VLA Host Relay`。填写 `Host Url`（例如 `http://<Luna 主控 IP>:8000`），继续使用 UTXR 原有 DDS 发布，打开要用的手柄位姿和 `/xr/controller/input`。

基座和左右工具的校准位姿暂时在脚本内设为零平移、零旋转。该配置假设 `base_link` 与 `xr_origin` 对齐，左右末端与相应手柄坐标系对齐。

在 Apex 先选择 IK 输入 `set_ik_input=2`，再选择关节输入 `set_input=1`。确认切源成功后，松开相应侧握把再按下，以该侧的小幅位姿变化做联调。

新的 XR 手柄位姿触发 `POST /action`。HTTP 同时只处理一个请求，忙时每侧只保留最新位姿。请求发送 `control_mode="eef"`、`action_mode="absolute"`，并按需包含 `eef_left`、`eef_right`。每侧是 `base_link` 下的绝对 `[x, y, z, qx, qy, qz, qw]`。对应扳机随该侧动作发送为 `gripper_left/right`。按照 1.1.7.7 交付接口，Host 负责封装 `IKInputEnvelope`。VLA 模式与原生 VR 的 TCP 9010 会话分开。

松开握把、输入超过 250 ms 或追踪失效后，客户端停止发送对应侧的新目标。HTTP 错误后需要松开再按住才会恢复输出。松手无法撤回 Host 已接收的动作，实际停止/超时行为需在目标版本上验证。

参考 [Apex 切源与 VLA Host 接口](https://gento-teleoperation-apex.github.io/Apex_doc_center/software/apex-teleop/customer-interfaces) 和 [原生 VR 会话端口](https://gento-teleoperation-apex.github.io/Apex_doc_center/advanced/troubleshooting)。

