#include "cdds_runtime.h"

#include <atomic>
#include <cstdlib>

#if defined(_WIN32)
#include <windows.h>
#endif

namespace {
std::atomic<dds_entity_t> participant{0};
}

dds_entity_t cdds_runtime_start(int domain_id, const char* xml)
{
    if (xml && *xml) {
#if defined(_WIN32)
        _putenv_s("CYCLONEDDS_URI", xml);
        SetEnvironmentVariableA("CYCLONEDDS_URI", xml);
#else
        setenv("CYCLONEDDS_URI", xml, 1);
#endif
    }
    const auto handle = dds_create_participant(static_cast<dds_domainid_t>(domain_id), nullptr, nullptr);
    if (handle > 0) participant.store(handle);
    return handle;
}

void cdds_runtime_stop()
{
    const auto handle = participant.exchange(0);
    if (handle > 0) dds_delete(handle);
}

dds_entity_t cdds_runtime_participant()
{
    return participant.load();
}
