#include <foxglove_dds/scene.hpp>

#include <chrono>
#include <cmath>
#include <iostream>
#include <limits>
#include <thread>

using namespace foxglove_dds;
using namespace std::chrono_literals;

namespace {

void require(bool valid, const char* expression, int line)
{
    if (!valid) {
        throw std::runtime_error("line " + std::to_string(line) + ": " + expression);
    }
}

#define CHECK(expression) require(static_cast<bool>(expression), #expression, __LINE__)

char* borrowed(const char* text) { return const_cast<char*>(text); }

template<class Sequence, class T, std::size_t size> void bind(Sequence& sequence, T (&data)[size])
{
    sequence = {size, size, data, false};
}

foxglove_msgs_msg_dds__FrameTransform_ tf(builtin_interfaces_msg_dds__Time_ time, const char* parent, const char* child,
                           geometry_msgs_msg_dds__Vector3_ position, geometry_msgs_msg_dds__Quaternion_ rotation = {0, 0, 0, 1})
{
    return {time, borrowed(parent), borrowed(child), position, rotation};
}

void frame_history()
{
    SceneFrameManager frames(3, 4);
    CHECK(frames.apply(tf({1, 50}, "map", "base", {1, 0, 0}, {0, 0, 2, 2})));
    CHECK(frames.apply(tf({1, 50}, "base", "tool", {2, 0, 0})));
    CHECK(frames.apply(tf({1, 50}, "map", "display", {-1, 0, 0})));

    CHECK(!frames.resolve("map", "tool", {1, 49}));
    auto display_from_tool = frames.resolve("display", "tool", {1, 50});
    CHECK(display_from_tool);
    CHECK(std::abs(display_from_tool->translation.x - 2) < 1e-12);
    CHECK(std::abs(display_from_tool->translation.y - 2) < 1e-12);
    auto tool_from_display = frames.resolve("tool", "display", {2, 0});
    CHECK(tool_from_display);
    CHECK(std::abs(tool_from_display->translation.x + 2) < 1e-12);
    CHECK(std::abs(tool_from_display->translation.y - 2) < 1e-12);

    CHECK(frames.apply(tf({4, 0}, "display", "tool", {4, 0, 0})));
    CHECK(frames.apply(tf({3, 0}, "base", "tool", {3, 0, 0})));
    CHECK(frames.apply(tf({3, 0}, "base", "tool", {5, 0, 0})));
    const auto before_reparenting = frames.resolve("base", "tool", {3, 999999999});
    CHECK(before_reparenting && std::abs(before_reparenting->translation.x - 5) < 1e-12);
    const auto after_reparenting = frames.resolve("display", "tool", {4, 0});
    CHECK(after_reparenting && std::abs(after_reparenting->translation.x - 4) < 1e-12);

    CHECK(frames.apply(tf({5, 0}, "display", "tool", {5, 0, 0})));
    CHECK(!frames.apply(tf({2, 0}, "display", "tool", {0, 0, 0})));
    CHECK(!frames.resolve("base", "tool", {2, 0}));
    CHECK(!frames.apply(tf({0, 0}, "same", "same", {})));
    CHECK(!frames.apply(tf({0, 1000000000}, "map", "other", {})));
    CHECK(!frames.apply(tf({0, 0}, "map", "other", {}, {0, 0, 0, 0})));
    CHECK(!frames.apply(tf({0, 0}, "map", "other", {std::numeric_limits<double>::infinity(), 0, 0})));
    CHECK(frames.apply(tf({6, 0}, "tool", "map", {})));
    CHECK(!frames.apply(tf({6, 0}, "tool", "other", {})));
    CHECK(!frames.resolve("display", "tool", {6, 0}));
    CHECK(frames.resolve("isolated", "isolated", {0, 0}));
    frames.clear();
    CHECK(!frames.resolve("map", "base", {8, 0}));

    // The view check measures arrival age independently of simulation or ROS time.
    CHECK(frames.apply(tf({0, 0}, "map", "floor", {1, 0, 0})));
    CHECK(frames.apply(tf({2, 0}, "floor", "base", {2, 0, 0})));
    const auto fresh = frames.resolve("map", "base", {200, 0}, 1000000000);
    CHECK(fresh && fresh->translation.x == 3);
    CHECK(frames.resolve("map", "floor", {200, 0}, 1000000000));
    std::this_thread::sleep_for(2ms);
    CHECK(frames.apply(tf({2, 0}, "floor", "base", {2, 0, 0})));
    CHECK(!frames.resolve("map", "base", {200, 0}, 1000000));
}

struct RenderStats {
    int created = 0;
    int destroyed = 0;
    int visible = 0;
    int transforms = 0;
    std::map<std::string, double> positions;
};

class TestObject : public SceneRenderObject {
public:
    TestObject(RenderStats& stats, const std::string& topic, const SceneEntityPtr& entity)
        : stats_(stats), key_(topic + "/" + entity->id), entity_(entity) { ++stats_.created; }

    ~TestObject() override
    {
        if (visible_) {
            --stats_.visible;
        }
        stats_.positions.erase(key_);
        ++stats_.destroyed;
    }

    void set_transform(const RigidTransform& transform) override
    {
        stats_.positions[key_] = transform.translation.x;
        ++stats_.transforms;
    }

    void set_visible(bool visible) override
    {
        CHECK(visible != visible_);
        visible_ = visible;
        stats_.visible += visible ? 1 : -1;
    }

private:
    RenderStats& stats_;
    std::string key_;
    SceneEntityPtr entity_;
    bool visible_ = false;
};

class TestBackend : public SceneRenderBackend {
public:
    std::unique_ptr<SceneRenderObject> create(const std::string& topic, const SceneEntityPtr& entity) override
    {
        return std::make_unique<TestObject>(stats, topic, entity);
    }

    RenderStats stats;
};

void entities_and_renderer()
{
    SceneFrameManager frames(1);
    SceneEntityManager entities(2);
    TestBackend backend;
    SceneRenderer renderer(backend);
    char text[] = "payload";
    char meta[] = "value";
    std::uint8_t model_bytes[] = {1, 2, 3};
    geometry_msgs_msg_dds__Point_ points[] = {{1, 2, 3}};
    foxglove_msgs_msg_dds__Color_ colors[] = {{1, 0, 0, 1}};
    std::uint32_t indices[] = {0};
    foxglove_msgs_msg_dds__LinePrimitive_ lines[1]{};
    bind(lines[0].points, points);
    bind(lines[0].colors, colors);
    bind(lines[0].indices, indices);
    foxglove_msgs_msg_dds__TriangleListPrimitive_ triangles[1]{};
    bind(triangles[0].points, points);
    bind(triangles[0].colors, colors);
    bind(triangles[0].indices, indices);
    foxglove_msgs_msg_dds__KeyValuePair_ metadata[] = {{borrowed("key"), meta}};
    foxglove_msgs_msg_dds__ModelPrimitive_ models[1]{};
    models[0].url = borrowed("model.glb");
    models[0].media_type = borrowed("model/gltf-binary");
    bind(models[0].data, model_bytes);
    foxglove_msgs_msg_dds__TextPrimitive_ texts[1]{};
    texts[0].text = text;

    foxglove_msgs_msg_dds__SceneEntity_ source[1]{};
    source[0].id = borrowed("object");
    source[0].frame_id = borrowed("base");
    source[0].timestamp = {1, 50};
    source[0].lifetime = {3, 0};
    bind(source[0].metadata, metadata);
    bind(source[0].texts, texts);
    bind(source[0].models, models);
    bind(source[0].lines, lines);
    bind(source[0].triangles, triangles);
    foxglove_msgs_msg_dds__SceneUpdate_ update{};
    bind(update.entities, source);
    CHECK(entities.apply("fixed", update) == 0);
    source[0].frame_locked = true;
    source[0].lifetime = {};
    CHECK(entities.apply("moving", update) == 0);
    CHECK(entities.apply("over_capacity", update) == 1);
    text[0] = 'X';
    meta[0] = 'X';
    model_bytes[0] = 0;
    points[0].x = 0;
    colors[0].r = 0;
    indices[0] = 99;

    CHECK(entities.snapshot({1, 49}, "map", frames).entities.empty());
    auto snapshot = entities.snapshot({1, 50}, "map", frames);
    CHECK(snapshot.entities.size() == 2);
    const auto& owned = *snapshot.entities[0].entity;
    CHECK(std::string_view(owned.texts._buffer[0].text) == "payload");
    CHECK(std::string_view(owned.metadata._buffer[0].value) == "value");
    CHECK(std::string_view(owned.models._buffer[0].url) == "model.glb");
    CHECK(owned.models._buffer[0].data._buffer[0] == 1);
    CHECK(owned.lines._buffer[0].points._buffer[0].x == 1);
    CHECK(owned.lines._buffer[0].colors._buffer[0].r == 1);
    CHECK(owned.triangles._buffer[0].indices._buffer[0] == 0);
    CHECK(renderer.render(snapshot) == 0);

    CHECK(frames.apply(tf({1, 50}, "map", "base", {2, 0, 0})));
    CHECK(renderer.render(entities.snapshot({1, 50}, "map", frames)) == 2);
    CHECK(backend.stats.positions["fixed/object"] == 2);
    CHECK(backend.stats.positions["moving/object"] == 2);
    CHECK(frames.apply(tf({3, 0}, "map", "base", {4, 0, 0})));
    CHECK(renderer.render(entities.snapshot({3, 0}, "map", frames)) == 2);
    CHECK(backend.stats.positions["fixed/object"] == 2);
    CHECK(backend.stats.positions["moving/object"] == 4);
    CHECK(backend.stats.created == 2 && backend.stats.transforms == 3);
    CHECK(renderer.render(entities.snapshot({4, 49}, "map", frames)) == 2);
    CHECK(renderer.render(entities.snapshot({4, 50}, "map", frames)) == 1);
    CHECK(backend.stats.destroyed == 1 && backend.stats.visible == 1);
    CHECK(std::string_view(owned.texts._buffer[0].text) == "payload");

    frames.clear();
    CHECK(renderer.render(entities.snapshot({5, 0}, "map", frames)) == 0);
    CHECK(backend.stats.destroyed == 1 && backend.stats.visible == 0);
    CHECK(frames.apply(tf({5, 0}, "map", "base", {6, 0, 0})));
    CHECK(renderer.render(entities.snapshot({5, 0}, "map", frames)) == 1);
    CHECK(backend.stats.created == 2);

    // Deleting then adding the same ID in one delta recreates only that resource.
    foxglove_msgs_msg_dds__SceneEntityDeletion_ deletion[] = {{{0, 0}, foxglove_msgs_msg_dds__SceneEntityDeletion_Constants_MATCHING_ID, source[0].id}};
    bind(update.deletions, deletion);
    source[0].timestamp = {5, 0};
    CHECK(entities.apply("fixed", update) == 0);
    CHECK(entities.apply("moving", update) == 0);
    CHECK(renderer.render(entities.snapshot({5, 0}, "map", frames)) == 2);
    CHECK(backend.stats.created == 4 && backend.stats.destroyed == 2);
    update.entities = {};
    deletion[0].type = foxglove_msgs_msg_dds__SceneEntityDeletion_Constants_ALL;
    CHECK(entities.apply("fixed", update) == 0);
    CHECK(renderer.render(entities.snapshot({5, 0}, "map", frames)) == 1);
    CHECK(backend.stats.destroyed == 3);
    renderer.clear();
    CHECK(backend.stats.destroyed == 4 && backend.stats.visible == 0);
}

class DdsEntity {
public:
    explicit DdsEntity(dds_entity_t value) : value(value) { CHECK(value > 0); }
    ~DdsEntity() { dds_delete(value); }
    DdsEntity(const DdsEntity&) = delete;
    DdsEntity& operator=(const DdsEntity&) = delete;
    const dds_entity_t value;
};

template<class Ready> void wait_until(Ready ready)
{
    const auto deadline = std::chrono::steady_clock::now() + 5s;
    while (!ready()) {
        CHECK(std::chrono::steady_clock::now() < deadline);
        std::this_thread::sleep_for(5ms);
    }
}

bool has_reader(dds_entity_t writer)
{
    dds_publication_matched_status_t status{};
    CHECK(dds_get_publication_matched_status(writer, &status) == DDS_RETCODE_OK);
    return status.current_count != 0;
}

void dds_loopback()
{
    constexpr dds_domainid_t domain_id = 198;
    const DdsEntity domain(dds_create_domain(domain_id,
        "<CycloneDDS><Domain><General><Interfaces><NetworkInterface address=\"127.0.0.1\"/>"
        "</Interfaces><AllowMulticast>false</AllowMulticast></General><Discovery>"
        "<ParticipantIndex>auto</ParticipantIndex><Peers><Peer Address=\"127.0.0.1\"/></Peers>"
        "</Discovery></Domain></CycloneDDS>"));
    const DdsEntity source(dds_create_participant(domain_id, nullptr, nullptr));
    const DdsEntity target(dds_create_participant(domain_id, nullptr, nullptr));

    SceneReceiverOptions options;
    options.scene_topics.push_back("rt/foxglove/test_overlay");
    SceneReceiver receiver(target.value, options);
    receiver.start();
    receiver.start();
    CHECK(receiver.running());
    Writer<foxglove_msgs_msg_dds__SceneUpdate_> scene(source.value, options.scene_topics[0].c_str());
    Writer<foxglove_msgs_msg_dds__SceneUpdate_> overlay(source.value, options.scene_topics[1].c_str());
    Writer<foxglove_msgs_msg_dds__FrameTransforms_> frames(source.value, options.frame_transforms_topic.c_str());
    wait_until([&] {
        return has_reader(scene.handle()) && has_reader(overlay.handle()) && has_reader(frames.handle());
    });

    // A single transform from WebSocket ingress can complete a DDS transform chain.
    CHECK(receiver.apply_frame_transform(tf({1, 0}, "world", "base", {2, 0, 0})));
    foxglove_msgs_msg_dds__FrameTransform_ wire_tf[] = {tf({1, 0}, "base", "tool", {3, 0, 0})};
    foxglove_msgs_msg_dds__FrameTransforms_ batch{};
    bind(batch.transforms, wire_tf);
    CHECK(frames.write(batch) == DDS_RETCODE_OK);

    std::uint8_t bytes[] = {42, 24};
    foxglove_msgs_msg_dds__ModelPrimitive_ model[1]{};
    model[0].media_type = borrowed("model/gltf-binary");
    model[0].scale = {1, 1, 1};
    model[0].pose.orientation.w = 1;
    bind(model[0].data, bytes);
    foxglove_msgs_msg_dds__SceneEntity_ entity[1]{};
    entity[0].frame_id = borrowed("tool");
    entity[0].id = borrowed("sample");
    entity[0].timestamp = {1, 0};
    entity[0].frame_locked = true;
    bind(entity[0].models, model);
    foxglove_msgs_msg_dds__SceneUpdate_ update{};
    bind(update.entities, entity);
    CHECK(scene.write(update) == DDS_RETCODE_OK);
    CHECK(overlay.write(update) == DDS_RETCODE_OK);
    wait_until([&] {
        receiver.rethrow_if_failed();
        const auto stats = receiver.stats();
        return stats.scene_samples == 2 && stats.transform_samples == 2;
    });
    const auto snapshot = receiver.snapshot({2, 0}, "world");
    CHECK(snapshot.entities.size() == 2);
    for (const auto& placed : snapshot.entities) {
        CHECK(placed.fixed_from_entity_frame);
        CHECK(placed.fixed_from_entity_frame->translation.x == 5);
        CHECK(placed.entity->models._buffer[0].data._length == 2);
        CHECK(placed.entity->models._buffer[0].data._buffer[0] == 42);
    }

    receiver.stop();
    receiver.stop();
    CHECK(!receiver.running());
    foxglove_msgs_msg_dds__SceneEntityDeletion_ deletion[] = {{{2, 0}, foxglove_msgs_msg_dds__SceneEntityDeletion_Constants_ALL, nullptr}};
    update.entities = {};
    bind(update.deletions, deletion);
    CHECK(scene.write(update) == DDS_RETCODE_OK);
    receiver.start();
    wait_until([&] { receiver.rethrow_if_failed(); return receiver.stats().scene_samples == 3; });
    CHECK(receiver.snapshot({2, 0}, "world").entities.size() == 1);
    receiver.stop();
    receiver.clear();
    CHECK(receiver.snapshot({2, 0}, "world").entities.empty());
    CHECK(snapshot.entities[0].entity->models._buffer[0].data._buffer[0] == 42);

    // The generic C reader rejects a smaller array after a larger loan request.
    fxdds_reader* raw = nullptr;
    CHECK(fxdds_reader_open(target.value, "rt/foxglove/test_loan", &foxglove_msgs_msg_dds__FrameTransforms__desc,
                            nullptr, &raw) == DDS_RETCODE_OK);
    std::unique_ptr<fxdds_reader, decltype(&fxdds_reader_close)> reader(raw, fxdds_reader_close);
    void* samples[4]{};
    dds_sample_info_t info[4]{};
    CHECK(fxdds_take_loan(reader.get(), samples, info, 4) == 0);
    CHECK(fxdds_take_loan(reader.get(), samples, info, 1) == DDS_RETCODE_BAD_PARAMETER);
    Writer<foxglove_msgs_msg_dds__FrameTransforms_> raw_writer(source.value, "rt/foxglove/test_loan");
    wait_until([&] { return has_reader(raw_writer.handle()); });
    CHECK(raw_writer.write(batch) == DDS_RETCODE_OK);
    dds_return_t count = 0;
    wait_until([&] { count = fxdds_take_loan(reader.get(), samples, info, 4); return count != 0; });
    CHECK(count == 1 && info[0].valid_data);
    const auto& received = *static_cast<const foxglove_msgs_msg_dds__FrameTransforms_*>(samples[0]);
    CHECK(received.transforms._length == 1 && received.transforms._buffer[0].translation.x == 3);
    CHECK(fxdds_return_loan(reader.get(), samples, count + 1) == DDS_RETCODE_BAD_PARAMETER);
    CHECK(fxdds_return_loan(reader.get(), samples, count) == DDS_RETCODE_OK);
}

} // namespace

int main(int argc, char** argv)
{
    try {
        const std::string_view mode = argc > 1 ? argv[1] : "";
        if (mode == "state") {
            frame_history();
            entities_and_renderer();
        } else if (mode == "dds_loopback") {
            dds_loopback();
        } else {
            throw std::invalid_argument("expected state or dds_loopback");
        }
    } catch (const std::exception& error) {
        std::cerr << error.what() << '\n';
        return 1;
    }
}
