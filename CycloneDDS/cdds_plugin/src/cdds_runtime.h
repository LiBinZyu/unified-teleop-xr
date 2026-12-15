#ifndef CDDS_RUNTIME_H
#define CDDS_RUNTIME_H

#include <dds/dds.h>

#ifdef __cplusplus
extern "C" {
#endif

/* The plugin owns start/stop. Background readers may observe the current handle. */
dds_entity_t cdds_runtime_start(int domain_id, const char* xml);
void cdds_runtime_stop(void);
dds_entity_t cdds_runtime_participant(void);

#ifdef __cplusplus
}
#endif

#endif
