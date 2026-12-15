#include <foxglove_dds/scene.hpp>

#include "scene_time.hpp"

#include <cstring>
#include <limits>
#include <type_traits>

namespace foxglove_dds {
namespace {

template<class Sequence> void allocate_sequence(Sequence& out, const Sequence& source)
{
    using Element = std::remove_pointer_t<decltype(out._buffer)>;
    if (source._length == 0) {
        return;
    }
    if (!source._buffer || source._length > std::numeric_limits<std::size_t>::max() / sizeof(Element)) {
        throw std::invalid_argument("invalid Foxglove sequence");
    }
    auto* data = static_cast<Element*>(dds_alloc(sizeof(Element) * source._length));
    out = {source._length, source._length, data, true};
}

template<class Sequence> void copy_array(Sequence& out, const Sequence& source)
{
    allocate_sequence(out, source);
    if (out._length != 0) {
        std::memcpy(out._buffer, source._buffer, sizeof(*out._buffer) * out._length);
    }
}

template<class Sequence, class Copy> void copy_sequence(Sequence& out, const Sequence& source, Copy copy)
{
    allocate_sequence(out, source);
    for (std::uint32_t i = 0; i < out._length; ++i) {
        copy(out._buffer[i], source._buffer[i]);
    }
}

void copy_metadata(foxglove_msgs_msg_dds__KeyValuePair_& out, const foxglove_msgs_msg_dds__KeyValuePair_& source)
{
    out.key = dds_string_dup(source.key);
    out.value = dds_string_dup(source.value);
}

void copy_line(foxglove_msgs_msg_dds__LinePrimitive_& out, const foxglove_msgs_msg_dds__LinePrimitive_& source)
{
    out.type = source.type;
    out.pose = source.pose;
    out.thickness = source.thickness;
    out.scale_invariant = source.scale_invariant;
    out.color = source.color;
    copy_array(out.points, source.points);
    copy_array(out.colors, source.colors);
    copy_array(out.indices, source.indices);
}

void copy_triangles(foxglove_msgs_msg_dds__TriangleListPrimitive_& out, const foxglove_msgs_msg_dds__TriangleListPrimitive_& source)
{
    out.pose = source.pose;
    out.color = source.color;
    copy_array(out.points, source.points);
    copy_array(out.colors, source.colors);
    copy_array(out.indices, source.indices);
}

void copy_text(foxglove_msgs_msg_dds__TextPrimitive_& out, const foxglove_msgs_msg_dds__TextPrimitive_& source)
{
    out.pose = source.pose;
    out.billboard = source.billboard;
    out.font_size = source.font_size;
    out.scale_invariant = source.scale_invariant;
    out.color = source.color;
    out.text = dds_string_dup(source.text);
}

void copy_model(foxglove_msgs_msg_dds__ModelPrimitive_& out, const foxglove_msgs_msg_dds__ModelPrimitive_& source)
{
    out.pose = source.pose;
    out.scale = source.scale;
    out.color = source.color;
    out.override_color = source.override_color;
    out.url = dds_string_dup(source.url);
    out.media_type = dds_string_dup(source.media_type);
    copy_array(out.data, source.data);
}

SceneEntityPtr copy_entity(const foxglove_msgs_msg_dds__SceneEntity_& source)
{
    // Use the generated descriptor to release partial copies and nested data.
    auto* data = static_cast<foxglove_msgs_msg_dds__SceneEntity_*>(dds_alloc(sizeof(foxglove_msgs_msg_dds__SceneEntity_)));
    std::shared_ptr<foxglove_msgs_msg_dds__SceneEntity_> out(data, [](foxglove_msgs_msg_dds__SceneEntity_* entity) {
        foxglove_msgs_msg_dds__SceneEntity__free(entity, DDS_FREE_ALL);
    });
    out->timestamp = source.timestamp;
    out->frame_id = dds_string_dup(source.frame_id ? source.frame_id : "");
    out->id = dds_string_dup(source.id ? source.id : "");
    out->lifetime = source.lifetime;
    out->frame_locked = source.frame_locked;
    copy_sequence(out->metadata, source.metadata, copy_metadata);
    copy_array(out->arrows, source.arrows);
    copy_array(out->cubes, source.cubes);
    copy_array(out->spheres, source.spheres);
    copy_array(out->cylinders, source.cylinders);
    copy_sequence(out->lines, source.lines, copy_line);
    copy_sequence(out->triangles, source.triangles, copy_triangles);
    copy_sequence(out->texts, source.texts, copy_text);
    copy_sequence(out->models, source.models, copy_model);
    return out;
}

} // namespace

SceneEntityManager::SceneEntityManager(std::size_t max_entities, PrepareEntity prepare_entity)
    : max_entities_(max_entities), prepare_entity_(prepare_entity)
{
    if (max_entities_ == 0) {
        throw std::invalid_argument("max_entities must be positive");
    }
}

std::size_t SceneEntityManager::apply(const std::string& topic, const foxglove_msgs_msg_dds__SceneUpdate_& update)
{
    if (topic.empty() || !detail::has_buffer(update.deletions) || !detail::has_buffer(update.entities)) {
        throw std::invalid_argument("invalid scene topic or update sequence");
    }

    // Match the Foxglove 3D panel: delete in arrival order within this topic.
    for (std::uint32_t i = 0; i < update.deletions._length; ++i) {
        const auto& deletion = update.deletions._buffer[i];
        if (deletion.type == foxglove_msgs_msg_dds__SceneEntityDeletion_Constants_ALL) {
            auto entry = entities_.lower_bound({topic, {}});
            while (entry != entities_.end() && entry->first.first == topic) {
                entry = entities_.erase(entry);
            }
        } else if (deletion.type == foxglove_msgs_msg_dds__SceneEntityDeletion_Constants_MATCHING_ID) {
            entities_.erase({topic, std::string(detail::text(deletion.id))});
        }
    }

    std::size_t rejected = 0;
    for (std::uint32_t i = 0; i < update.entities._length; ++i) {
        const auto& entity = update.entities._buffer[i];
        if (!detail::valid(entity.timestamp) || entity.lifetime.sec < 0 ||
            entity.lifetime.nanosec >= detail::nanoseconds_per_second) {
            ++rejected;
            continue;
        }

        auto key = std::make_pair(topic, std::string(detail::text(entity.id)));
        if (entities_.size() == max_entities_ && entities_.find(key) == entities_.end()) {
            ++rejected;
            continue;
        }
        const auto lifetime = entity.lifetime.sec * detail::nanoseconds_per_second + entity.lifetime.nanosec;
        std::optional<std::int64_t> expires;
        if (lifetime != 0) {
            expires = detail::nanoseconds(entity.timestamp) + lifetime;
        }
        auto view = entity;
        if (prepare_entity_) prepare_entity_(view);
        entities_.insert_or_assign(std::move(key), Entry{copy_entity(view), expires});
    }
    return rejected;
}

void SceneEntityManager::prune(builtin_interfaces_msg_dds__Time_ now)
{
    const auto now_ns = detail::checked_nanoseconds(now);
    for (auto entry = entities_.begin(); entry != entities_.end();) {
        if (entry->second.expires_ns && now_ns >= *entry->second.expires_ns) {
            entry = entities_.erase(entry);
        } else {
            ++entry;
        }
    }
}

SceneSnapshot SceneEntityManager::snapshot(builtin_interfaces_msg_dds__Time_ now, std::string_view fixed_frame,
                                           const SceneFrameManager& frames)
{
    if (fixed_frame.empty()) {
        throw std::invalid_argument("fixed_frame must be nonempty");
    }
    prune(now);
    const auto now_ns = detail::nanoseconds(now);
    SceneSnapshot result{now, std::string(fixed_frame), {}};
    result.entities.reserve(entities_.size());

    std::map<std::pair<std::string_view, std::int64_t>, std::optional<RigidTransform>> resolved;
    for (const auto& [key, entry] : entities_) {
        const auto& entity = *entry.entity;
        if (detail::nanoseconds(entity.timestamp) > now_ns) {
            continue;
        }
        const auto time = entity.frame_locked ? now : entity.timestamp;
        auto [transform, inserted] = resolved.try_emplace({entity.frame_id, detail::nanoseconds(time)});
        if (inserted) {
            transform->second = frames.resolve(fixed_frame, entity.frame_id, time);
        }
        result.entities.push_back({key.first, entry.entity, transform->second});
    }
    return result;
}

} // namespace foxglove_dds
