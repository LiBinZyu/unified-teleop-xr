#include "cdds_scene.h"
#include "cdds_runtime.h"

#include <foxglove_dds/scene.hpp>

#include <algorithm>
#include <list>
#include <limits>
#include <string_view>

namespace {
using namespace foxglove_dds;

constexpr uint32_t max_model_bytes_per_entity = 4 * 1024 * 1024;

SceneReceiverOptions receiver_options(const char* scene_topic, const char* transforms_topic)
{
    SceneReceiverOptions options;
    options.scene_topics = {scene_topic};
    options.frame_transforms_topic = transforms_topic;
    options.max_entities = 512;
    options.copy_samples = true;
    options.prepare_entity = [](foxglove_msgs_msg_dds__SceneEntity_& entity) {
        // The SDK deep-copies this view. Retain only geometry that Unity can draw.
        entity.metadata = {};
        entity.lines = {};
        entity.triangles = {};
        entity.texts = {};
        uint32_t bytes_left = max_model_bytes_per_entity;
        uint32_t models = 0;
        for (; models < std::min(entity.models._length, 16u); ++models) {
            const auto size = entity.models._buffer[models].data._length;
            if (size > bytes_left) break;
            bytes_left -= size;
        }
        entity.models._length = models;
        entity.cubes._length = std::min(entity.cubes._length, 256u);
        entity.spheres._length = std::min(entity.spheres._length, 256u);
        entity.cylinders._length = std::min(entity.cylinders._length, 256u);
        entity.arrows._length = std::min(entity.arrows._length, 256u);
    };
    return options;
}

template<class Point, class Rotation>
cdds_scene_pose pose(const Point& p, const Rotation& q)
{
    return {float(p.x), float(p.y), float(p.z), float(q.x), float(q.y), float(q.z), float(q.w)};
}

struct DrawList {
    cdds_scene_primitive* output;
    int capacity;
    int count = 0;
    bool truncated = false;

    void add(cdds_scene_pose frame, const geometry_msgs_msg_dds__Pose_& geometry,
        const foxglove_msgs_msg_dds__Color_& color, const geometry_msgs_msg_dds__Vector3_& size,
        int shape, float bottom = 1, float top = 1, float offset = 0)
    {
        if (count == capacity) {
            truncated = true;
            return;
        }
        output[count++] = {
            frame, pose(geometry.position, geometry.orientation),
            float(size.x), float(size.y), float(size.z),
            float(color.r), float(color.g), float(color.b), float(color.a),
            bottom, top, offset, shape
        };
    }
};

uint64_t asset_id(const foxglove_msgs_msg_dds__ModelPrimitive_& model)
{
    uint64_t hash = 14695981039346656037ull;
    const auto append = [&](uint8_t byte) { hash = (hash ^ byte) * 1099511628211ull; };
    for (char byte : std::string_view(model.media_type ? model.media_type : ""))
        append(static_cast<uint8_t>(byte));
    append(0);
    for (uint32_t i = 0; i < model.data._length; ++i) append(model.data._buffer[i]);
    return hash;
}

class DrawObject final : public SceneRenderObject {
public:
    DrawObject(std::list<DrawObject*>& objects, SceneEntityPtr entity)
        : entity(std::move(entity)), assets(this->entity->models._length),
          objects_(objects), entry_(objects.insert(objects.end(), this))
    {
        for (uint32_t i = 0; i < this->entity->models._length; ++i)
            assets[i] = asset_id(this->entity->models._buffer[i]);
    }
    ~DrawObject() override { objects_.erase(entry_); }

    void set_transform(const RigidTransform& value) override { transform = value; }
    void set_visible(bool value) override { visible = value; }

    const SceneEntityPtr entity;
    std::vector<uint64_t> assets;
    RigidTransform transform;
    bool visible = false;

private:
    std::list<DrawObject*>& objects_;
    std::list<DrawObject*>::iterator entry_;
};

class DrawBackend final : public SceneRenderBackend {
public:
    std::unique_ptr<SceneRenderObject> create(const std::string&, const SceneEntityPtr& entity) override
    {
        return std::make_unique<DrawObject>(objects, entity);
    }

    std::list<DrawObject*> objects;
};

struct SceneSession {
    SceneSession(dds_entity_t handle, const SceneReceiverOptions& options)
        : participant(handle), receiver(handle, options), renderer(backend)
    {
        receiver.start();
    }

    const dds_entity_t participant;
    SceneReceiver receiver;
    DrawBackend backend;
    SceneRenderer renderer;
};
}

struct cdds_scene {
    const SceneReceiverOptions options;
    const std::string fixed_frame;
    std::unique_ptr<SceneSession> session;
};

int cdds_scene_create(const char* scene_topic,
    const char* transforms_topic, const char* fixed_frame, cdds_scene** out_scene)
{
    if (!out_scene) return DDS_RETCODE_BAD_PARAMETER;
    *out_scene = nullptr;
    if (!scene_topic || !*scene_topic || !transforms_topic || !fixed_frame || !*fixed_frame)
        return DDS_RETCODE_BAD_PARAMETER;
    try {
        *out_scene = new cdds_scene{receiver_options(scene_topic, transforms_topic), fixed_frame, nullptr};
        return 0;
    } catch (...) {
        return DDS_RETCODE_ERROR;
    }
}

int cdds_scene_snapshot(cdds_scene* scene, cdds_scene_primitive* output, int capacity, int* truncated, int* connected)
{
    if (!scene || !output || capacity <= 0 || !truncated || !connected) return DDS_RETCODE_BAD_PARAMETER;
    *truncated = 0;
    *connected = 0;
    const auto participant = cdds_runtime_participant();
    if (scene->session && scene->session->participant != participant) scene->session.reset();
    if (participant <= 0) return 0;

    try {
        if (!scene->session) scene->session = std::make_unique<SceneSession>(participant, scene->options);
        auto& session = *scene->session;
        constexpr int64_t ns_per_second = 1000000000;
        const auto now = dds_time();
        session.receiver.rethrow_if_failed();
        auto snapshot = session.receiver.snapshot(
            {int32_t(now / ns_per_second), uint32_t(now % ns_per_second)}, scene->fixed_frame);
        for (auto& placement : snapshot.entities) {
            if (!placement.entity->frame_id || !*placement.entity->frame_id)
                placement.fixed_from_entity_frame = RigidTransform{};
        }
        session.renderer.render(snapshot);
        DrawList draw{output, capacity};
        for (const auto* object : session.backend.objects) {
            if (!object->visible) continue;
            const auto& entity = *object->entity;
            const auto frame = pose(object->transform.translation, object->transform.rotation);
            for (uint32_t i = 0; i < entity.cubes._length; ++i) {
                const auto& p = entity.cubes._buffer[i];
                draw.add(frame, p.pose, p.color, p.size, CDDS_SCENE_CUBE);
            }
            for (uint32_t i = 0; i < entity.spheres._length; ++i) {
                const auto& p = entity.spheres._buffer[i];
                draw.add(frame, p.pose, p.color, p.size, CDDS_SCENE_SPHERE);
            }
            for (uint32_t i = 0; i < entity.cylinders._length; ++i) {
                const auto& p = entity.cylinders._buffer[i];
                draw.add(frame, p.pose, p.color, p.size, CDDS_SCENE_CYLINDER, float(p.bottom_scale), float(p.top_scale));
            }
            for (uint32_t i = 0; i < entity.arrows._length; ++i) {
                const auto& p = entity.arrows._buffer[i];
                if (p.shaft_length > 0 && p.shaft_diameter > 0)
                    draw.add(frame, p.pose, p.color, {p.shaft_diameter, p.shaft_diameter, p.shaft_length},
                        CDDS_SCENE_ARROW_SEGMENT, 1, 1, float(p.shaft_length * 0.5));
                if (p.head_length > 0 && p.head_diameter > 0)
                    draw.add(frame, p.pose, p.color, {p.head_diameter, p.head_diameter, p.head_length},
                        CDDS_SCENE_ARROW_SEGMENT, 1, 0, float(p.shaft_length + p.head_length * 0.5));
            }
            if (draw.truncated) break;
        }
        if (participant != cdds_runtime_participant()) return 0;
        *truncated = draw.truncated;
        *connected = 1;
        return draw.count;
    } catch (const DdsError& error) {
        return participant == cdds_runtime_participant() ? error.code() : 0;
    } catch (...) {
        return DDS_RETCODE_ERROR;
    }
}

int cdds_scene_lookup_pose(const cdds_scene* scene, const char* source, cdds_scene_pose* output)
{
    if (!scene || !source || !*source || !output || scene->fixed_frame == source)
        return DDS_RETCODE_BAD_PARAMETER;
    if (!scene->session || scene->session->participant != cdds_runtime_participant()) return 0;
    try {
        const auto result = scene->session->receiver.resolve(scene->fixed_frame, source,
            {std::numeric_limits<int32_t>::max(), 999999999u}, 500000000);
        if (!result) return 0;
        *output = pose(result->translation, result->rotation);
        return 1;
    } catch (...) {
        return DDS_RETCODE_ERROR;
    }
}

void cdds_scene_close(cdds_scene* scene)
{
    delete scene;
}

int cdds_scene_models(const cdds_scene* scene, cdds_scene_model* output, int capacity, int* truncated)
{
    if (!scene || !output || capacity <= 0 || !truncated) return DDS_RETCODE_BAD_PARAMETER;
    *truncated = 0;
    if (!scene->session || scene->session->participant != cdds_runtime_participant()) return 0;
    int count = 0;
    for (const auto* object : scene->session->backend.objects) {
        if (!object->visible) continue;
        const auto frame = pose(object->transform.translation, object->transform.rotation);
        const auto& models = object->entity->models;
        for (uint32_t i = 0; i < models._length; ++i) {
            const auto& model = models._buffer[i];
            if (model.data._length == 0 && (!model.url || !*model.url)) continue;
            if (count == capacity) {
                *truncated = 1;
                return count;
            }
            output[count++] = {
                frame, pose(model.pose.position, model.pose.orientation),
                float(model.scale.x), float(model.scale.y), float(model.scale.z),
                float(model.color.r), float(model.color.g), float(model.color.b), float(model.color.a),
                model.override_color ? 1u : 0u, object->assets[i],
                model.media_type, model.data._buffer, model.data._length
            };
        }
    }
    return count;
}
