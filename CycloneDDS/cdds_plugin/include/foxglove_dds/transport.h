#ifndef FOXGLOVE_DDS_TRANSPORT_H
#define FOXGLOVE_DDS_TRANSPORT_H

#include <dds/dds.h>

#ifdef __cplusplus
extern "C" {
#endif

typedef struct fxdds_writer fxdds_writer;
typedef struct fxdds_reader fxdds_reader;

/* Both endpoints borrow the participant and own their DDS entities. Close
 * them before deleting the participant and after outstanding calls/loans end.
 * A null QoS pointer uses CycloneDDS defaults. Topic names go to DDS verbatim. */
dds_return_t fxdds_writer_open(dds_entity_t participant, const char *topic,
    const dds_topic_descriptor_t *type, const dds_qos_t *qos, fxdds_writer **out);
dds_return_t fxdds_reader_open(dds_entity_t participant, const char *topic,
    const dds_topic_descriptor_t *type, const dds_qos_t *qos, fxdds_reader **out);
void fxdds_writer_close(fxdds_writer *writer);
void fxdds_reader_close(fxdds_reader *reader);

/* These borrowed handles can be used with native CycloneDDS status APIs.
 * Attach the read condition to a waitset to wait for data. */
dds_entity_t fxdds_writer_handle(const fxdds_writer *writer);
dds_entity_t fxdds_reader_handle(const fxdds_reader *reader);
dds_entity_t fxdds_reader_condition(const fxdds_reader *reader);

/* The sample and its fields are borrowed until write returns. */
dds_return_t fxdds_write(const fxdds_writer *writer, const void *sample);

/* Supply capacity pointers initialized to NULL and capacity sample-info slots.
 * Keep capacity constant or increase it for a given reader (CycloneDDS 0.10
 * caches its largest loan). Serialize take/return on each reader and use
 * these functions for all loans on it. A positive result is a loan count.
 * Inspect valid_data before dereferencing. Return the same array and count. */
dds_return_t fxdds_take_loan(fxdds_reader *reader, void **samples,
    dds_sample_info_t *info, uint32_t capacity);
dds_return_t fxdds_return_loan(fxdds_reader *reader, void **samples, int32_t count);

#ifdef __cplusplus
}
#endif

#endif
