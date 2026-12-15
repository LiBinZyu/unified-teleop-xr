#include <foxglove_dds/scene.hpp>

namespace foxglove_dds {
namespace {

bool same_transform(const RigidTransform& a, const RigidTransform& b)
{
    return a.translation.x == b.translation.x && a.translation.y == b.translation.y &&
           a.translation.z == b.translation.z && a.rotation.x == b.rotation.x &&
           a.rotation.y == b.rotation.y && a.rotation.z == b.rotation.z && a.rotation.w == b.rotation.w;
}

} // namespace

struct SceneRenderer::Impl {
    struct Entry {
        SceneEntityPtr entity;
        std::unique_ptr<SceneRenderObject> object;
        std::optional<RigidTransform> fixed_transform;
        std::optional<RigidTransform> last_transform;
        bool visible = false;
        bool present = false;

        void show(const RigidTransform& transform)
        {
            if (!last_transform || !same_transform(*last_transform, transform)) {
                object->set_transform(transform);
                last_transform = transform;
            }
            if (!visible) {
                object->set_visible(true);
                visible = true;
            }
        }

        void hide()
        {
            if (visible) {
                object->set_visible(false);
                visible = false;
            }
        }
    };

    explicit Impl(SceneRenderBackend& backend) : backend(backend) {}

    SceneRenderBackend& backend;
    std::string fixed_frame;
    std::map<std::pair<std::string, std::string>, Entry> entries;
};

SceneRenderer::SceneRenderer(SceneRenderBackend& backend) : impl_(std::make_unique<Impl>(backend)) {}
SceneRenderer::~SceneRenderer() = default;

std::size_t SceneRenderer::render(const SceneSnapshot& snapshot)
{
    if (impl_->fixed_frame != snapshot.fixed_frame) {
        clear();
        impl_->fixed_frame = snapshot.fixed_frame;
    }

    for (auto& item : impl_->entries) {
        item.second.present = false;
    }
    std::size_t visible = 0;
    for (const auto& placement : snapshot.entities) {
        if (!placement.entity) {
            throw std::invalid_argument("scene snapshot contains an empty entity");
        }
        const auto* id = placement.entity->id ? placement.entity->id : "";
        auto& entry = impl_->entries[{placement.topic, id}];
        if (entry.entity != placement.entity) {
            entry.object.reset();
            entry = {};
            entry.entity = placement.entity;
        }
        entry.present = true;

        auto transform = placement.fixed_from_entity_frame;
        if (!placement.entity->frame_locked) {
            if (!entry.fixed_transform) {
                entry.fixed_transform = transform;
            }
            transform = entry.fixed_transform;
        }
        if (!transform) {
            entry.hide();
            continue;
        }
        if (!entry.object) {
            entry.object = impl_->backend.create(placement.topic, entry.entity);
        }
        if (entry.object) {
            entry.show(*transform);
            ++visible;
        }
    }

    for (auto item = impl_->entries.begin(); item != impl_->entries.end();) {
        if (!item->second.present) {
            item = impl_->entries.erase(item);
        } else {
            ++item;
        }
    }
    return visible;
}

void SceneRenderer::clear() noexcept
{
    impl_->entries.clear();
}

} // namespace foxglove_dds
