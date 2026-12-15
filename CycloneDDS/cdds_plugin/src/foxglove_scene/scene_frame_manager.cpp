#include <foxglove_dds/scene.hpp>

#include "scene_time.hpp"

#include <algorithm>
#include <cmath>
#include <iterator>
#include <set>

namespace foxglove_dds {
namespace {

bool finite(const geometry_msgs_msg_dds__Vector3_& v)
{
    return std::isfinite(v.x) && std::isfinite(v.y) && std::isfinite(v.z);
}

std::optional<geometry_msgs_msg_dds__Quaternion_> normalize(geometry_msgs_msg_dds__Quaternion_ q)
{
    if (!std::isfinite(q.x) || !std::isfinite(q.y) || !std::isfinite(q.z) || !std::isfinite(q.w)) {
        return std::nullopt;
    }
    const auto scale = std::max({std::abs(q.x), std::abs(q.y), std::abs(q.z), std::abs(q.w)});
    if (scale == 0) {
        return std::nullopt;
    }
    q = {q.x / scale, q.y / scale, q.z / scale, q.w / scale};
    const auto length = std::sqrt(q.x * q.x + q.y * q.y + q.z * q.z + q.w * q.w);
    return geometry_msgs_msg_dds__Quaternion_{q.x / length, q.y / length, q.z / length, q.w / length};
}

geometry_msgs_msg_dds__Quaternion_ multiply(const geometry_msgs_msg_dds__Quaternion_& a, const geometry_msgs_msg_dds__Quaternion_& b)
{
    return {
        a.w * b.x + a.x * b.w + a.y * b.z - a.z * b.y,
        a.w * b.y - a.x * b.z + a.y * b.w + a.z * b.x,
        a.w * b.z + a.x * b.y - a.y * b.x + a.z * b.w,
        a.w * b.w - a.x * b.x - a.y * b.y - a.z * b.z,
    };
}

geometry_msgs_msg_dds__Quaternion_ conjugate(const geometry_msgs_msg_dds__Quaternion_& q)
{
    return {-q.x, -q.y, -q.z, q.w};
}

geometry_msgs_msg_dds__Vector3_ rotate(const geometry_msgs_msg_dds__Quaternion_& q, const geometry_msgs_msg_dds__Vector3_& v)
{
    const auto rotated = multiply(multiply(q, {v.x, v.y, v.z, 0}), conjugate(q));
    return {rotated.x, rotated.y, rotated.z};
}

RigidTransform compose(const RigidTransform& a, const RigidTransform& b)
{
    const auto v = rotate(a.rotation, b.translation);
    return {{v.x + a.translation.x, v.y + a.translation.y, v.z + a.translation.z},
            multiply(a.rotation, b.rotation)};
}

RigidTransform inverse(const RigidTransform& transform)
{
    const auto& v = transform.translation;
    const auto rotation = conjugate(transform.rotation);
    return {rotate(rotation, {-v.x, -v.y, -v.z}), rotation};
}

} // namespace

SceneFrameManager::SceneFrameManager(std::size_t history_per_frame, std::size_t max_frames)
    : history_per_frame_(history_per_frame), max_frames_(max_frames)
{
    if (history_per_frame_ == 0 || max_frames_ == 0) {
        throw std::invalid_argument("frame history and frame count limits must be positive");
    }
}

bool SceneFrameManager::apply(const foxglove_msgs_msg_dds__FrameTransform_& transform)
{
    const auto parent = detail::text(transform.parent_frame_id);
    const auto child = detail::text(transform.child_frame_id);
    if (parent.empty() || child.empty() || parent == child || !detail::valid(transform.timestamp) ||
        !finite(transform.translation)) {
        return false;
    }
    const auto rotation = normalize(transform.rotation);
    if (!rotation) {
        return false;
    }

    const auto time = detail::nanoseconds(transform.timestamp);
    auto frame = frames_.find(child);
    if (frame == frames_.end()) {
        if (frames_.size() >= max_frames_) {
            return false;
        }
        History history;
        history.push_back({time, std::string(parent), {transform.translation, *rotation}, std::chrono::steady_clock::now()});
        frames_.emplace(child, std::move(history));
        return true;
    }

    auto& history = frame->second;
    if (history.size() == history_per_frame_ && time < history.front().timestamp_ns) {
        return false;
    }
    const auto insertion = std::lower_bound(history.begin(), history.end(), time,
        [](const Sample& sample, std::int64_t t) { return sample.timestamp_ns < t; });
    Sample sample{time, std::string(parent), {transform.translation, *rotation}, std::chrono::steady_clock::now()};
    if (insertion != history.end() && insertion->timestamp_ns == time) {
        sample.received = insertion->received;
        *insertion = std::move(sample);
    } else {
        history.insert(insertion, std::move(sample));
        if (history.size() > history_per_frame_) {
            history.erase(history.begin());
        }
    }
    return true;
}

std::size_t SceneFrameManager::apply(const foxglove_msgs_msg_dds__FrameTransforms_& transforms)
{
    if (!detail::has_buffer(transforms.transforms)) {
        throw std::invalid_argument("invalid frame transforms sequence");
    }
    std::size_t rejected = 0;
    for (std::uint32_t i = 0; i < transforms.transforms._length; ++i) {
        if (!apply(transforms.transforms._buffer[i])) {
            ++rejected;
        }
    }
    return rejected;
}

const SceneFrameManager::Sample* SceneFrameManager::latest_at(std::string_view frame, std::int64_t time) const
{
    const auto child = frames_.find(frame);
    if (child == frames_.end()) {
        return nullptr;
    }
    const auto& history = child->second;
    const auto next = std::upper_bound(history.begin(), history.end(), time,
        [](std::int64_t t, const Sample& sample) { return t < sample.timestamp_ns; });
    return next == history.begin() ? nullptr : &*std::prev(next);
}

std::optional<RigidTransform> SceneFrameManager::resolve(std::string_view target, std::string_view source,
                                                         builtin_interfaces_msg_dds__Time_ time, std::int64_t max_age_ns) const
{
    const auto timestamp = detail::checked_nanoseconds(time);
    if (target.empty() || source.empty()) {
        return std::nullopt;
    }
    if (target == source) {
        return RigidTransform{};
    }

    const auto cutoff = max_age_ns > 0
        ? std::chrono::steady_clock::now() - std::chrono::nanoseconds(max_age_ns)
        : std::chrono::steady_clock::time_point{};
    const auto stale = [&](const Sample& sample) {
        return max_age_ns > 0 && sample.timestamp_ns != 0 && sample.received < cutoff;
    };
    std::map<std::string_view, RigidTransform> ancestors;
    RigidTransform ancestor_from_source;
    for (;;) {
        if (!ancestors.emplace(source, ancestor_from_source).second) {
            return std::nullopt;
        }
        const auto* sample = latest_at(source, timestamp);
        if (!sample || stale(*sample)) {
            break;
        }
        ancestor_from_source = compose(sample->transform, ancestor_from_source);
        source = sample->parent;
    }

    std::set<std::string_view> visited;
    RigidTransform ancestor_from_target;
    while (visited.emplace(target).second) {
        const auto shared = ancestors.find(target);
        if (shared != ancestors.end()) {
            auto result = compose(inverse(ancestor_from_target), shared->second);
            if (!finite(result.translation)) {
                return std::nullopt;
            }
            return result;
        }
        const auto* sample = latest_at(target, timestamp);
        if (!sample || stale(*sample)) {
            break;
        }
        ancestor_from_target = compose(sample->transform, ancestor_from_target);
        target = sample->parent;
    }
    return std::nullopt;
}

} // namespace foxglove_dds
