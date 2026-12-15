#ifndef CDDS_SCENE_H
#define CDDS_SCENE_H

#include "cdds_plugin.h"

#ifdef __cplusplus
extern "C" {
#endif

typedef struct cdds_scene cdds_scene;

enum {
    CDDS_SCENE_CUBE,
    CDDS_SCENE_SPHERE,
    CDDS_SCENE_CYLINDER,
    CDDS_SCENE_ARROW_SEGMENT
};

typedef struct {
    float x, y, z, qx, qy, qz, qw;
} cdds_scene_pose;

typedef struct {
    cdds_scene_pose frame, pose;
    float size_x, size_y, size_z, r, g, b, a;
    /* Cylinders use a Z axis. Arrow segments turn toward +X of pose and offset along it. */
    float bottom_scale, top_scale, arrow_offset;
    int32_t shape;
} cdds_scene_primitive;

typedef struct {
    cdds_scene_pose frame, pose;
    float scale_x, scale_y, scale_z, r, g, b, a;
    uint32_t override_color;
    uint64_t asset_id;
    const char* media_type;
    const uint8_t* data;
    uint32_t data_size;
} cdds_scene_model;

/* Call on a worker. The scene follows the participant owned by cdds_init/cdds_shutdown. */
CDDS_EXPORT int cdds_scene_create(const char* scene_topic,
    const char* transforms_topic, const char* fixed_frame, cdds_scene** out_scene);
/* Writes a complete render snapshot in ROS coordinates, returning its length or a DDS error.
 * With no active participant it returns an empty snapshot and sets connected to zero. */
CDDS_EXPORT int cdds_scene_snapshot(cdds_scene* scene, cdds_scene_primitive* output,
    int capacity, int* truncated, int* connected);
/* Visible models from the last snapshot. Pointers are borrowed until the next snapshot or close. */
CDDS_EXPORT int cdds_scene_models(const cdds_scene* scene, cdds_scene_model* output, int capacity, int* truncated);
/* Resolves a frame from the current receiver, returning 1, 0 if unavailable, or a DDS error. */
CDDS_EXPORT int cdds_scene_lookup_pose(const cdds_scene* scene, const char* source, cdds_scene_pose* output);
CDDS_EXPORT void cdds_scene_close(cdds_scene* scene);

#ifdef __cplusplus
}
#endif

#endif
