# Tianji 接入测试模块

## Luna 1.1.7.7 / VLA Host

在测试场景中添加一个 `Tianji VLA Host Relay`。VLA Host 地址在脚本中固定为 `http://6.6.7.100:8000`。继续使用 UTXR 原有 DDS 发布，打开要用的手柄位姿和 `/xr/controller/input`。

基座和左右工具的校准位姿暂时在脚本内设为零平移、零旋转。该配置假设 `base_link` 与 `xr_origin` 对齐，左右末端与相应手柄坐标系对齐。

启动发布后，松开相应侧握把再按下。首次有有效动作时，组件通过同一主机的 Apex Backend（端口 `8080`）先调用 `set_ik_input=2`（VLA），再调用 `set_input=1`（Teleop/QP）。两步都须返回 `ok:true` 和 `data.success:true`，组件才开始向 VLA Host 发送动作。Host 正在人工介入或切换时会阻止这次初始化。切源失败后，请核对 Apex 实际来源，再重新启用组件。

新的 XR 手柄位姿触发 `POST /action`。HTTP 同时只处理一个请求，忙时每侧只保留最新位姿。请求发送 `control_mode="eef"`，并携带所有当前有效且使能的 `eef_left`、`eef_right`，因为 Host 会用每次请求替换整组目标。每侧是 `base_link` 下的绝对 `[x, y, z, qx, qy, qz, qw]`。对应扳机随该侧动作发送为 `gripper_left/right`。按照 1.1.7.7 交付接口，Host 负责封装 `IKInputEnvelope`。VLA 模式与原生 VR 的 TCP 9010 会话分开。

松开握把、输入超过 250 ms 或追踪失效后，客户端停止发送对应侧的新目标。两侧都停止更新时，由 Host 的 EEF 超时机制撤销目标，文档给出的默认值是 0.5 秒。动作请求报错或被人工介入屏蔽后，需要松开再按住才会恢复输出。

参考 [Apex 切源与 VLA Host 接口](https://gento-teleoperation-apex.github.io/Apex_doc_center/software/apex-teleop/customer-interfaces) 和 [原生 VR 会话端口](https://gento-teleoperation-apex.github.io/Apex_doc_center/advanced/troubleshooting)。

