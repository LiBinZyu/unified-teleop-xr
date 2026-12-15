set(foxglove_scene_root "${CMAKE_CURRENT_LIST_DIR}/..")
set(foxglove_transport_source "${foxglove_scene_root}/transport.c")
set(foxglove_scene_sources
    "${foxglove_scene_root}/scene_entity_manager.cpp"
    "${foxglove_scene_root}/scene_frame_manager.cpp"
    "${foxglove_scene_root}/scene_receiver.cpp"
    "${foxglove_scene_root}/scene_renderer.cpp")
