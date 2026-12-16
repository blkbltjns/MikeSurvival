extends SceneTree

# Set the native window before the game reads its viewport size for LOD and sky sampling.
func _initialize():
    start_sim.call_deferred()

func start_sim():
    root.mode = Window.MODE_WINDOWED
    root.size = Vector2i(1280, 720)
    var scene = load(ProjectSettings.get_setting("application/run/main_scene")).instantiate()
    root.add_child(scene)
    current_scene = scene
