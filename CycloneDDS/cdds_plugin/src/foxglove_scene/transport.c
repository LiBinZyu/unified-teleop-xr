#include <foxglove_dds/transport.h>

#include <limits.h>
#include <stdlib.h>

struct fxdds_writer {
    dds_entity_t topic;
    dds_entity_t handle;
};

struct fxdds_reader {
    dds_entity_t topic;
    dds_entity_t handle;
    dds_entity_t condition;
    uint32_t loan_capacity;
    int32_t loan_count;
    void **loan_samples;
};

static void delete_entity(dds_entity_t entity)
{
    if (entity > 0) {
        dds_delete(entity);
    }
}

dds_return_t fxdds_writer_open(dds_entity_t participant, const char *topic,
    const dds_topic_descriptor_t *type, const dds_qos_t *qos, fxdds_writer **out)
{
    if (!out) {
        return DDS_RETCODE_BAD_PARAMETER;
    }
    *out = NULL;
    if (!topic || !*topic || !type) {
        return DDS_RETCODE_BAD_PARAMETER;
    }
    fxdds_writer *writer = calloc(1, sizeof(*writer));
    if (!writer) {
        return DDS_RETCODE_OUT_OF_RESOURCES;
    }
    writer->topic = dds_create_topic(participant, type, topic, NULL, NULL);
    if (writer->topic < 0) {
        dds_return_t result = writer->topic;
        fxdds_writer_close(writer);
        return result;
    }
    writer->handle = dds_create_writer(participant, writer->topic, qos, NULL);
    if (writer->handle < 0) {
        dds_return_t result = writer->handle;
        fxdds_writer_close(writer);
        return result;
    }
    *out = writer;
    return DDS_RETCODE_OK;
}

dds_return_t fxdds_reader_open(dds_entity_t participant, const char *topic,
    const dds_topic_descriptor_t *type, const dds_qos_t *qos, fxdds_reader **out)
{
    if (!out) {
        return DDS_RETCODE_BAD_PARAMETER;
    }
    *out = NULL;
    if (!topic || !*topic || !type) {
        return DDS_RETCODE_BAD_PARAMETER;
    }
    fxdds_reader *reader = calloc(1, sizeof(*reader));
    if (!reader) {
        return DDS_RETCODE_OUT_OF_RESOURCES;
    }
    reader->topic = dds_create_topic(participant, type, topic, NULL, NULL);
    if (reader->topic < 0) {
        dds_return_t result = reader->topic;
        fxdds_reader_close(reader);
        return result;
    }
    reader->handle = dds_create_reader(participant, reader->topic, qos, NULL);
    if (reader->handle < 0) {
        dds_return_t result = reader->handle;
        fxdds_reader_close(reader);
        return result;
    }
    reader->condition = dds_create_readcondition(reader->handle, DDS_ANY_STATE);
    if (reader->condition < 0) {
        dds_return_t result = reader->condition;
        fxdds_reader_close(reader);
        return result;
    }
    *out = reader;
    return DDS_RETCODE_OK;
}

void fxdds_writer_close(fxdds_writer *writer)
{
    if (writer) {
        delete_entity(writer->handle);
        delete_entity(writer->topic);
        free(writer);
    }
}

void fxdds_reader_close(fxdds_reader *reader)
{
    if (reader) {
        delete_entity(reader->condition);
        delete_entity(reader->handle);
        delete_entity(reader->topic);
        free(reader);
    }
}

dds_entity_t fxdds_writer_handle(const fxdds_writer *writer)
{
    return writer ? writer->handle : DDS_RETCODE_BAD_PARAMETER;
}

dds_entity_t fxdds_reader_handle(const fxdds_reader *reader)
{
    return reader ? reader->handle : DDS_RETCODE_BAD_PARAMETER;
}

dds_entity_t fxdds_reader_condition(const fxdds_reader *reader)
{
    return reader ? reader->condition : DDS_RETCODE_BAD_PARAMETER;
}

dds_return_t fxdds_write(const fxdds_writer *writer, const void *sample)
{
    if (!writer || !sample) {
        return DDS_RETCODE_BAD_PARAMETER;
    }
    return dds_write(writer->handle, sample);
}

dds_return_t fxdds_take_loan(fxdds_reader *reader, void **samples,
    dds_sample_info_t *info, uint32_t capacity)
{
    if (!reader || !samples || !info || capacity == 0 || capacity > INT32_MAX || samples[0]) {
        return DDS_RETCODE_BAD_PARAMETER;
    }
    if (reader->loan_samples) {
        return DDS_RETCODE_PRECONDITION_NOT_MET;
    }
    if (capacity < reader->loan_capacity) {
        return DDS_RETCODE_BAD_PARAMETER;
    }
    reader->loan_capacity = capacity;
    dds_return_t result = dds_take_wl(reader->condition, samples, info, capacity);
    if (result > 0) {
        reader->loan_samples = samples;
        reader->loan_count = result;
    }
    return result;
}

dds_return_t fxdds_return_loan(fxdds_reader *reader, void **samples, int32_t count)
{
    if (!reader || !samples || count <= 0 ||
        samples != reader->loan_samples || count != reader->loan_count) {
        return DDS_RETCODE_BAD_PARAMETER;
    }
    dds_return_t result = dds_return_loan(reader->handle, samples, count);
    if (result >= 0) {
        reader->loan_samples = NULL;
        reader->loan_count = 0;
    }
    return result;
}
