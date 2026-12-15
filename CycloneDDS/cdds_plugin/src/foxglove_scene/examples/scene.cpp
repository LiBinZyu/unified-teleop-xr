#include <foxglove_dds/scene.hpp>

#include <chrono>
#include <iostream>
#include <thread>

using namespace foxglove_dds;
using namespace std::chrono_literals;

namespace {

class CubeObject : public SceneRenderObject {
public:
    explicit CubeObject(std::string id) : id_(std::move(id)) {}

    void set_transform(const RigidTransform& pose) override { translation_ = pose.translation; }

    void set_visible(bool visible) override
    {
        if (visible) {
            std::cout << id_ << " at (" << translation_.x << ", " << translation_.y
                      << ", " << translation_.z << ")\n";
        }
    }

private:
    std::string id_;
    geometry_msgs_msg_dds__Vector3_ translation_{};
};

class ConsoleBackend : public SceneRenderBackend {
public:
    std::unique_ptr<SceneRenderObject> create(const std::string&, const SceneEntityPtr& entity) override
    {
        if (entity->cubes._length == 0) {
            return nullptr;
        }
        const auto& size = entity->cubes._buffer[0].size;
        std::cout << "Cube dimensions (" << size.x << ", " << size.y << ", " << size.z << ")\n";
        return std::make_unique<CubeObject>(entity->id);
    }
};

void check(dds_return_t result, const char* operation)
{
    if (result < 0) {
        throw DdsError(operation, result);
    }
}

template<class Ready> void wait_until(Ready ready, const char* timeout)
{
    const auto deadline = std::chrono::steady_clock::now() + 5s;
    while (!ready()) {
        if (std::chrono::steady_clock::now() >= deadline) {
            throw std::runtime_error(timeout);
        }
        std::this_thread::sleep_for(10ms);
    }
}

bool matched(dds_entity_t writer)
{
    dds_publication_matched_status_t status{};
    check(dds_get_publication_matched_status(writer, &status), "checking DDS discovery");
    return status.current_count > 0;
}

void run(dds_entity_t participant)
{
    SceneReceiverOptions options;
    SceneReceiver receiver(participant, options);
    receiver.start();

    Writer<foxglove_msgs_msg_dds__SceneUpdate_> scene(participant, options.scene_topics[0].c_str());
    Writer<foxglove_msgs_msg_dds__FrameTransforms_> frames(participant, options.frame_transforms_topic.c_str());
    wait_until([&] { return matched(scene.handle()) && matched(frames.handle()); }, "DDS discovery timed out");

    char world[] = "world";
    char frame[] = "object_frame";
    char name[] = "example_cube";
    foxglove_msgs_msg_dds__FrameTransform_ transform{{1, 0}, world, frame, {2, 0, 1}, {0, 0, 0, 1}};
    foxglove_msgs_msg_dds__FrameTransforms_ batch{};
    batch.transforms = {1, 1, &transform, false};
    check(frames.write(batch), "publishing frame transforms");

    foxglove_msgs_msg_dds__CubePrimitive_ cube{};
    cube.pose.orientation.w = 1;
    cube.size = {1, 1, 1};
    cube.color = {0.2, 0.6, 1, 1};
    foxglove_msgs_msg_dds__SceneEntity_ entity{};
    entity.timestamp = {1, 0};
    entity.id = name;
    entity.frame_id = frame;
    entity.cubes = {1, 1, &cube, false};
    foxglove_msgs_msg_dds__SceneUpdate_ update{};
    update.entities = {1, 1, &entity, false};
    check(scene.write(update), "publishing scene update");

    ConsoleBackend backend;
    SceneRenderer renderer(backend);
    wait_until([&] {
        receiver.rethrow_if_failed();
        return renderer.render(receiver.snapshot({1, 0}, world)) == 1;
    }, "cube did not reach the renderer");
}

} // namespace

int main()
{
    const auto participant = dds_create_participant(DDS_DOMAIN_DEFAULT, nullptr, nullptr);
    try {
        check(participant, "creating DDS participant");
        run(participant);
    } catch (const std::exception& error) {
        std::cerr << error.what() << '\n';
        if (participant > 0) {
            dds_delete(participant);
        }
        return 1;
    }
    dds_delete(participant);
}
