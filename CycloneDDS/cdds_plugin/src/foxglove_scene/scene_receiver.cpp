#include <foxglove_dds/scene.hpp>

#include <array>
#include <atomic>
#include <cstring>
#include <exception>
#include <mutex>
#include <set>
#include <thread>

namespace foxglove_dds {
namespace {

dds_return_t check(dds_return_t result, const char* operation)
{
    if (result < 0) {
        throw DdsError(operation, result);
    }
    return result;
}

class WaitSet {
public:
    explicit WaitSet(dds_entity_t participant)
        : handle(check(dds_create_waitset(participant), "creating DDS waitset")) {}
    ~WaitSet() { dds_delete(handle); }
    WaitSet(const WaitSet&) = delete;
    WaitSet& operator=(const WaitSet&) = delete;

    const dds_entity_t handle;
};

class ReaderLoan {
public:
    explicit ReaderLoan(fxdds_reader* reader) : reader_(reader)
    {
        count = check(fxdds_take_loan(reader_, samples.data(), info.data(), capacity), "taking DDS samples");
    }
    ~ReaderLoan()
    {
        if (count > 0) {
            fxdds_return_loan(reader_, samples.data(), count);
        }
    }
    ReaderLoan(const ReaderLoan&) = delete;
    ReaderLoan& operator=(const ReaderLoan&) = delete;

    void release()
    {
        if (count > 0) {
            check(fxdds_return_loan(reader_, samples.data(), count), "returning DDS samples");
            count = 0;
        }
    }

    static constexpr std::uint32_t capacity = 16;
    std::array<void*, capacity> samples{};
    std::array<dds_sample_info_t, capacity> info{};
    dds_return_t count = 0;

private:
    fxdds_reader* reader_;
};

} // namespace

DdsError::DdsError(const char* operation, dds_return_t code)
    : std::runtime_error(std::string(operation) + ": " + dds_strretcode(code)), code_(code) {}

struct SceneReceiver::Impl {
    enum class Type { scene, transforms };
    using ReaderEndpoint = std::unique_ptr<fxdds_reader, decltype(&fxdds_reader_close)>;

    struct SampleDeleter {
        const dds_topic_descriptor_t* descriptor;
        void operator()(void* sample) const { dds_sample_free(sample, descriptor, DDS_FREE_ALL); }
    };

    struct Reader {
        Type type;
        std::string topic;
        ReaderEndpoint endpoint;
        std::unique_ptr<void, SampleDeleter> sample;
    };

    Impl(dds_entity_t participant, const SceneReceiverOptions& options)
        : entities(options.max_entities, options.prepare_entity),
          frames(options.history_per_frame, options.max_frames), waitset(participant)
    {
        check(dds_waitset_attach(waitset.handle, waitset.handle, 0), "attaching DDS stop trigger");
        std::unique_ptr<dds_qos_t, decltype(&dds_delete_qos)> defaults(dds_create_qos(), dds_delete_qos);
        dds_qset_reliability(defaults.get(), DDS_RELIABILITY_RELIABLE, DDS_MSECS(100));
        dds_qset_history(defaults.get(), DDS_HISTORY_KEEP_LAST, 64);
        const auto* scene_qos = options.scene_qos ? options.scene_qos : defaults.get();
        const auto* transform_qos = options.transform_qos ? options.transform_qos : defaults.get();

        std::set<std::string> names;
        auto add = [&](const std::string& topic, Type type, const dds_topic_descriptor_t& descriptor,
                       const dds_qos_t* qos) {
            if (topic.empty() || !names.insert(topic).second) {
                throw std::invalid_argument("receiver topic names must be nonempty and unique");
            }
            fxdds_reader* raw = nullptr;
            check(fxdds_reader_open(participant, topic.c_str(), &descriptor, qos, &raw), "opening DDS reader");
            ReaderEndpoint endpoint(raw, fxdds_reader_close);
            const auto attachment = static_cast<dds_attach_t>(readers.size() + 1);
            check(dds_waitset_attach(waitset.handle, fxdds_reader_condition(endpoint.get()), attachment),
                  "attaching DDS reader");
            std::unique_ptr<void, SampleDeleter> sample(nullptr, {&descriptor});
            if (options.copy_samples) {
                sample.reset(dds_alloc(descriptor.m_size));
                std::memset(sample.get(), 0, descriptor.m_size);
            }
            readers.push_back({type, topic, std::move(endpoint), std::move(sample)});
        };

        for (const auto& topic : options.scene_topics) {
            add(topic, Type::scene, foxglove_msgs_msg_dds__SceneUpdate__desc, scene_qos);
        }
        if (!options.frame_transforms_topic.empty()) {
            add(options.frame_transforms_topic, Type::transforms, foxglove_msgs_msg_dds__FrameTransforms__desc, transform_qos);
        }
        if (readers.empty()) {
            throw std::invalid_argument("receiver needs at least one DDS topic");
        }
    }

    void apply(const Reader& reader, const void* sample)
    {
        std::lock_guard lock(state_mutex);
        switch (reader.type) {
            case Type::scene:
                stats.rejected_entities += entities.apply(reader.topic,
                    *static_cast<const foxglove_msgs_msg_dds__SceneUpdate_*>(sample));
                ++stats.scene_samples;
                break;
            case Type::transforms:
                stats.rejected_transforms += frames.apply(
                    *static_cast<const foxglove_msgs_msg_dds__FrameTransforms_*>(sample));
                ++stats.transform_samples;
                break;
        }
    }

    void receive(Reader& reader)
    {
        if (reader.sample) {
            void* sample = reader.sample.get();
            dds_sample_info_t info{};
            const auto condition = fxdds_reader_condition(reader.endpoint.get());
            if (check(dds_take(condition, &sample, &info, 1, 1), "taking DDS sample") > 0 && info.valid_data)
                apply(reader, sample);
            return;
        }
        ReaderLoan loan(reader.endpoint.get());
        // Finish samples already removed from DDS before stopping. Scene updates are deltas.
        for (dds_return_t i = 0; i < loan.count; ++i) {
            if (loan.info[i].valid_data) apply(reader, loan.samples[i]);
        }
        loan.release();
    }

    void run() noexcept
    {
        try {
            std::vector<dds_attach_t> ready(readers.size() + 1);
            while (running.load()) {
                const auto count = check(dds_waitset_wait(waitset.handle, ready.data(), ready.size(), DDS_INFINITY),
                                         "waiting for DDS samples");
                for (dds_return_t i = 0; i < count && running.load(); ++i) {
                    if (ready[i] != 0) {
                        receive(readers[static_cast<std::size_t>(ready[i] - 1)]);
                    }
                }
            }
        } catch (...) {
            std::lock_guard lock(state_mutex);
            failure = std::current_exception();
        }
        running.store(false);
    }

    mutable std::mutex state_mutex;
    SceneEntityManager entities;
    SceneFrameManager frames;
    SceneReceiverStats stats;
    std::exception_ptr failure;

    std::vector<Reader> readers;
    WaitSet waitset;
    std::mutex lifecycle_mutex;
    std::atomic<bool> running{false};
    std::thread worker;
};

SceneReceiver::SceneReceiver(dds_entity_t participant, const SceneReceiverOptions& options)
    : impl_(std::make_unique<Impl>(participant, options)) {}

SceneReceiver::~SceneReceiver()
{
    stop();
}

void SceneReceiver::start()
{
    std::lock_guard lock(impl_->lifecycle_mutex);
    if (impl_->running.load()) {
        return;
    }
    if (impl_->worker.joinable()) {
        impl_->worker.join();
    }
    check(dds_waitset_set_trigger(impl_->waitset.handle, false), "resetting DDS stop trigger");
    {
        std::lock_guard state_lock(impl_->state_mutex);
        impl_->failure = nullptr;
    }
    impl_->running.store(true);
    try {
        impl_->worker = std::thread([impl = impl_.get()] { impl->run(); });
    } catch (...) {
        impl_->running.store(false);
        throw;
    }
}

void SceneReceiver::stop()
{
    std::lock_guard lock(impl_->lifecycle_mutex);
    if (impl_->worker.joinable()) {
        impl_->running.store(false);
        dds_waitset_set_trigger(impl_->waitset.handle, true);
        impl_->worker.join();
    }
}

bool SceneReceiver::running() const noexcept
{
    return impl_->running.load();
}

void SceneReceiver::rethrow_if_failed() const
{
    std::lock_guard lock(impl_->state_mutex);
    if (impl_->failure) {
        std::rethrow_exception(impl_->failure);
    }
}

SceneReceiverStats SceneReceiver::stats() const
{
    std::lock_guard lock(impl_->state_mutex);
    return impl_->stats;
}

bool SceneReceiver::apply_frame_transform(const foxglove_msgs_msg_dds__FrameTransform_& transform)
{
    std::lock_guard lock(impl_->state_mutex);
    const bool accepted = impl_->frames.apply(transform);
    ++impl_->stats.transform_samples;
    if (!accepted) {
        ++impl_->stats.rejected_transforms;
    }
    return accepted;
}

std::optional<RigidTransform> SceneReceiver::resolve(std::string_view target, std::string_view source,
                                                     builtin_interfaces_msg_dds__Time_ time, std::int64_t max_age_ns) const
{
    std::lock_guard lock(impl_->state_mutex);
    return impl_->frames.resolve(target, source, time, max_age_ns);
}

SceneSnapshot SceneReceiver::snapshot(builtin_interfaces_msg_dds__Time_ now, std::string_view fixed_frame)
{
    std::lock_guard lock(impl_->state_mutex);
    return impl_->entities.snapshot(now, fixed_frame, impl_->frames);
}

void SceneReceiver::clear()
{
    std::lock_guard lock(impl_->state_mutex);
    impl_->entities.clear();
    impl_->frames.clear();
}

} // namespace foxglove_dds
