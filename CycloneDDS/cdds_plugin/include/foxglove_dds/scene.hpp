#ifndef FOXGLOVE_DDS_SCENE_HPP
#define FOXGLOVE_DDS_SCENE_HPP

#include <foxglove_dds/transport.h>
#include <foxglove_msgs/msg/dds_/FrameTransforms_.h>
#include <foxglove_msgs/msg/dds_/SceneUpdate_.h>

#include <cstddef>
#include <cstdint>
#include <map>
#include <chrono>
#include <memory>
#include <optional>
#include <stdexcept>
#include <string>
#include <string_view>
#include <utility>
#include <vector>

namespace foxglove_dds {

class DdsError : public std::runtime_error {
public:
    DdsError(const char* operation, dds_return_t code);
    dds_return_t code() const noexcept { return code_; }

private:
    dds_return_t code_;
};

template<class Message> struct TopicDescriptor;

template<> struct TopicDescriptor<foxglove_msgs_msg_dds__SceneUpdate_> {
    static constexpr auto value = &foxglove_msgs_msg_dds__SceneUpdate__desc;
};
template<> struct TopicDescriptor<foxglove_msgs_msg_dds__FrameTransforms_> {
    static constexpr auto value = &foxglove_msgs_msg_dds__FrameTransforms__desc;
};

template<class Message> class Writer {
public:
    Writer(dds_entity_t participant, const char* topic, const dds_qos_t* qos = nullptr)
    {
        fxdds_writer* writer = nullptr;
        auto result = fxdds_writer_open(participant, topic, TopicDescriptor<Message>::value, qos, &writer);
        if (result < 0) {
            throw DdsError("opening DDS writer", result);
        }
        writer_.reset(writer);
    }

    [[nodiscard]] dds_return_t write(const Message& sample) const noexcept
    {
        return fxdds_write(writer_.get(), &sample);
    }

    dds_entity_t handle() const noexcept { return fxdds_writer_handle(writer_.get()); }

private:
    std::unique_ptr<fxdds_writer, decltype(&fxdds_writer_close)> writer_{nullptr, fxdds_writer_close};
};

// Maps points from a source frame into a target frame: p' = rotation * p + translation.
struct RigidTransform {
    geometry_msgs_msg_dds__Vector3_ translation{};
    geometry_msgs_msg_dds__Quaternion_ rotation{0, 0, 0, 1};
};

class SceneFrameManager {
public:
    explicit SceneFrameManager(std::size_t history_per_frame = 256, std::size_t max_frames = 1024);

    // Samples at equal child and timestamp replace each other. At capacity the
    // oldest sample for that child is evicted. Invalid or already evicted samples are rejected.
    bool apply(const foxglove_msgs_msg_dds__FrameTransform_& transform);
    std::size_t apply(const foxglove_msgs_msg_dds__FrameTransforms_& transforms);
    std::optional<RigidTransform> resolve(std::string_view target, std::string_view source,
                                          builtin_interfaces_msg_dds__Time_ time, std::int64_t max_age_ns = 0) const;
    void clear() noexcept { frames_.clear(); }

private:
    struct Sample {
        std::int64_t timestamp_ns;
        std::string parent;
        RigidTransform transform;
        std::chrono::steady_clock::time_point received;
    };
    using History = std::vector<Sample>;

    const Sample* latest_at(std::string_view frame, std::int64_t time) const;

    std::size_t history_per_frame_;
    std::size_t max_frames_;
    std::map<std::string, History, std::less<>> frames_;
};

// The SDK owns the entity and all nested data. Treat generated pointers as read-only.
using SceneEntityPtr = std::shared_ptr<const foxglove_msgs_msg_dds__SceneEntity_>;

struct ScenePlacement {
    std::string topic;
    SceneEntityPtr entity;
    std::optional<RigidTransform> fixed_from_entity_frame;
};

struct SceneSnapshot {
    builtin_interfaces_msg_dds__Time_ time{};
    std::string fixed_frame;
    std::vector<ScenePlacement> entities;
};

class SceneEntityManager {
public:
    // Can filter the shallow DDS view before the SDK copies it. Do not mutate pointed-to data.
    using PrepareEntity = void (*)(foxglove_msgs_msg_dds__SceneEntity_&);
    explicit SceneEntityManager(std::size_t max_entities = 4096, PrepareEntity prepare_entity = nullptr);

    // Applies deletions before additions. Returns the number of rejected additions.
    std::size_t apply(const std::string& topic, const foxglove_msgs_msg_dds__SceneUpdate_& update);
    void prune(builtin_interfaces_msg_dds__Time_ now);
    SceneSnapshot snapshot(builtin_interfaces_msg_dds__Time_ now, std::string_view fixed_frame,
                           const SceneFrameManager& frames);
    std::size_t size() const noexcept { return entities_.size(); }
    void clear() noexcept { entities_.clear(); }

private:
    struct Entry {
        SceneEntityPtr entity;
        std::optional<std::int64_t> expires_ns;
    };

    std::size_t max_entities_;
    PrepareEntity prepare_entity_;
    std::map<std::pair<std::string, std::string>, Entry> entities_;
};

struct SceneReceiverOptions {
    std::vector<std::string> scene_topics{"rt/foxglove/scene"};
    std::string frame_transforms_topic{"rt/foxglove/frame_transforms"};
    std::size_t max_entities = 4096;
    std::size_t history_per_frame = 256;
    std::size_t max_frames = 1024;
    const dds_qos_t* scene_qos = nullptr;
    const dds_qos_t* transform_qos = nullptr;
    SceneEntityManager::PrepareEntity prepare_entity = nullptr;
    // Keep read samples in caller-owned storage so an external owner can delete the reader.
    bool copy_samples = false;
};

struct SceneReceiverStats {
    std::uint64_t scene_samples = 0;
    std::uint64_t transform_samples = 0;
    std::uint64_t rejected_entities = 0;
    std::uint64_t rejected_transforms = 0;
};

class SceneReceiver {
public:
    // The participant must outlive the receiver unless copy_samples is enabled.
    // QoS is consumed in this constructor.
    explicit SceneReceiver(dds_entity_t participant, const SceneReceiverOptions& options = {});
    ~SceneReceiver();
    SceneReceiver(const SceneReceiver&) = delete;
    SceneReceiver& operator=(const SceneReceiver&) = delete;

    void start();
    void stop();
    bool running() const noexcept;
    void rethrow_if_failed() const;
    SceneReceiverStats stats() const;
    // Ingest a decoded single transform from a WebSocket adapter into the DDS frame history.
    bool apply_frame_transform(const foxglove_msgs_msg_dds__FrameTransform_& transform);
    std::optional<RigidTransform> resolve(std::string_view target, std::string_view source,
                                          builtin_interfaces_msg_dds__Time_ time, std::int64_t max_age_ns) const;
    SceneSnapshot snapshot(builtin_interfaces_msg_dds__Time_ now, std::string_view fixed_frame);
    void clear();

private:
    struct Impl;
    std::unique_ptr<Impl> impl_;
};

class SceneRenderObject {
public:
    virtual ~SceneRenderObject() = default;
    virtual void set_transform(const RigidTransform& fixed_from_entity_frame) = 0;
    virtual void set_visible(bool visible) = 0;
};

class SceneRenderBackend {
public:
    virtual ~SceneRenderBackend() = default;
    // Return an initially hidden object. Its destructor releases backend resources.
    virtual std::unique_ptr<SceneRenderObject> create(const std::string& topic,
                                                     const SceneEntityPtr& entity) = 0;
};

class SceneRenderer {
public:
    // The backend must outlive the renderer. Call and destroy on the rendering thread.
    explicit SceneRenderer(SceneRenderBackend& backend);
    ~SceneRenderer();
    SceneRenderer(const SceneRenderer&) = delete;
    SceneRenderer& operator=(const SceneRenderer&) = delete;

    // Reconciles resources against a complete snapshot and returns the visible count.
    std::size_t render(const SceneSnapshot& snapshot);
    void clear() noexcept;

private:
    struct Impl;
    std::unique_ptr<Impl> impl_;
};

} // namespace foxglove_dds

#endif
