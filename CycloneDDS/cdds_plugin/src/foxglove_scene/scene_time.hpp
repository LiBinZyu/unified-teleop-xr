#ifndef FOXGLOVE_DDS_SCENE_TIME_HPP
#define FOXGLOVE_DDS_SCENE_TIME_HPP

#include <builtin_interfaces/msg/dds_/Time_.h>

#include <cstdint>
#include <stdexcept>
#include <string_view>

namespace foxglove_dds::detail {

constexpr std::int64_t nanoseconds_per_second = 1000000000;

inline bool valid(builtin_interfaces_msg_dds__Time_ time) noexcept
{
    return time.nanosec < nanoseconds_per_second;
}

inline std::int64_t nanoseconds(builtin_interfaces_msg_dds__Time_ time) noexcept
{
    return time.sec * nanoseconds_per_second + time.nanosec;
}

inline std::int64_t checked_nanoseconds(builtin_interfaces_msg_dds__Time_ time)
{
    if (!valid(time)) {
        throw std::invalid_argument("scene time must have fewer than 1000000000 nanoseconds");
    }
    return nanoseconds(time);
}

inline std::string_view text(const char* value) noexcept
{
    return value ? std::string_view(value) : std::string_view{};
}

template<class Sequence> bool has_buffer(const Sequence& sequence) noexcept
{
    return sequence._length == 0 || sequence._buffer != nullptr;
}

} // namespace foxglove_dds::detail

#endif
