extends Node
## Bug reports from players. F2 anywhere freezes the game, takes a screenshot and opens a window
## to say what's wrong and draw on the picture. Each report is a folder:
##     report.md        what was typed, and what was going on in the game
##     screenshot.jpg   the screen, with anything drawn on it
##     and any files the game adds (see `attach_with`)
##
## It's first saved on the player's PC (user://bug_reports/waiting), then sent in the background:
##     1. on the studio's network: into <studio_root>/<folder>/Bug reports/<number>
##     2. anywhere else: to the online inbox, which emails the studio
## If neither can be reached it waits, and goes the next time the game starts or a report is made.
## tools/bugs.ps1 lists the reports, collects the online ones and marks them fixed.
##
## Works with nothing else done. A game can make its reports more useful:
##     BugReporter.player_name = "Robin"
##     BugReporter.describe_with = func() -> Dictionary: return {"Level": level, "Seed": seed}
##     BugReporter.attach_with = func() -> Dictionary: return {"game.save": save_bytes()}
##     BugReporter.open()      # From a menu button, or where there's no F2, like on a phone.
##
## Settings are in project.godot under [bug_reporter]; see the README.

## F2 was pressed, and nothing has been looked at yet: the moment to bring player_name up to date.
signal opening
## The window is on the screen.
signal opened
## It's gone, and the game goes on.
signal closed
## The report is written on this PC. (After `closed`.)
signal saved
## The waiting reports have been tried: `on_network` reached the studio's folder and `online`
## the online inbox.
signal sent(on_network: int, online: int)

const PEN := Color("#ff2d2d")
const PICTURE_WIDTH := 1920  # Bigger screenshots are shrunk to this.
const MAX_FILE := 3 * 1024 * 1024
const MAX_FILES := 4

## Who's playing. "" leaves it out.
var player_name := ""
## Returns more facts for the report, as {"Title": value}. Called before anything is frozen.
var describe_with := Callable()
## Returns files to go with the report, as {"game.save": PackedByteArray}. The names can end in
## jpg, png, txt, log, json, sav, save or dat.
var attach_with := Callable()
## False keeps the game running behind the window. (An online game should do that.)
var pause_game := true
## Autoloads that keep going while the window is open, such as one that shows the game's keys.
var keep_running: Array[Node] = []
## The window's canvas layer. The default is the highest the editor offers, so over everything.
var layer := 128:
	set(value):
		layer = value
		if _layer:
			_layer.layer = value
## False: reports left from last time wait until send_waiting() is called.
var send_at_start := true
var is_open := false

## The folder's name under the studio's, and what the inbox calls the game.
var folder := clean_name(_setting("folder", ProjectSettings.get_setting("application/config/name", "")))
var studio := _setting("studio", "the developers")
var studio_root := _setting("studio_root", "")
var inbox_url := _setting("inbox_url", "").trim_suffix("/")
var waiting_dir := "user://bug_reports/waiting"
var key := OS.find_keycode_from_string(_setting("key", "F2"))

var _layer: CanvasLayer
var _shade: ColorRect
var _picture: Picture
var _text: TextEdit
var _problem: Label
var _saved: Label
var _facts := ""
var _files := {}
var _thread: Thread
var _http: HTTPRequest
var _sending := false
var _send_again := false
var _was_paused := false
var _mouse_was := Input.MOUSE_MODE_VISIBLE
var _scale_was := -1
var _frozen: Array[Node] = []
var _muted: Array[Node] = []
var _focus_before: Control


static func _setting(name: String, otherwise: Variant) -> String:
	var value := str(ProjectSettings.get_setting("bug_reporter/" + name, ""))
	return value if value != "" else str(otherwise)


func _ready() -> void:
	process_mode = Node.PROCESS_MODE_ALWAYS
	_layer = CanvasLayer.new()
	_layer.layer = layer
	add_child(_layer)
	_http = HTTPRequest.new()
	_http.timeout = 60.0
	add_child(_http)
	# Not at once, so that the game's own autoloads can change the settings above first.
	_start.call_deferred()


func _start() -> void:
	if send_at_start and DisplayServer.get_name() != "headless":
		send_waiting()


func _exit_tree() -> void:
	if _thread:
		_thread.wait_to_finish()
		_thread = null


## Before the game sees the key.
func _input(event: InputEvent) -> void:
	var press := event as InputEventKey
	if press == null or not press.pressed:
		return
	if not is_open:
		if press.keycode == key and not press.echo:
			get_viewport().set_input_as_handled()
			open()
		return
	if press.keycode == KEY_ESCAPE:
		close()
	elif press.keycode in [KEY_ENTER, KEY_KP_ENTER]:
		if press.shift_pressed:
			_text.insert_text_at_caret("\n")
		elif not press.echo:
			save()
	elif press.keycode != key:
		return
	get_viewport().set_input_as_handled()


# --- Opening and closing ---------------------------------------------------------------------

func open() -> void:
	if is_open:
		return
	is_open = true
	opening.emit()
	# What was going on, before this window changes any of it.
	_facts = describe()
	_files = _attachments()
	_mouse_was = Input.mouse_mode
	_focus_before = get_viewport().gui_get_focus_owner()
	_freeze()
	var image: Image = null
	if DisplayServer.get_name() != "headless":
		await RenderingServer.frame_post_draw
		if not is_open:
			return
		image = get_viewport().get_texture().get_image()
	if image == null or image.is_empty():
		image = Image.create(1280, 720, false, Image.FORMAT_RGB8)
	elif get_viewport().use_hdr_2d and image.has_method("linear_to_srgb"):
		image.call("linear_to_srgb")
	_sharpen()
	_build()
	_picture.start(_fit(image))
	Input.mouse_mode = Input.MOUSE_MODE_VISIBLE
	_text.grab_focus()
	opened.emit()


func close() -> void:
	if not is_open:
		return
	is_open = false
	if is_instance_valid(_shade):
		_shade.queue_free()
		_shade = null
	if _scale_was >= 0:
		get_tree().root.content_scale_mode = _scale_was as Window.ContentScaleMode
		_scale_was = -1
	for n in _frozen:
		if is_instance_valid(n):
			n.process_mode = Node.PROCESS_MODE_ALWAYS
	_frozen.clear()
	for n in _muted:
		if is_instance_valid(n):
			n.set_process_input(true)
	_muted.clear()
	if pause_game:
		get_tree().paused = _was_paused
	Input.mouse_mode = _mouse_was
	if is_instance_valid(_focus_before) and _focus_before.is_visible_in_tree():
		_focus_before.grab_focus()
	_focus_before = null
	_files = {}
	closed.emit()


## Stops everything, also what normally runs while the game is paused.
func _freeze() -> void:
	if not pause_game:
		# At least nothing in the game hears the typing. (Code that asks Input itself should check
		# `is_open`.)
		for top in get_tree().root.get_children():
			for n: Node in ([top] + top.find_children("*", "", true, false)) if top != self and top not in keep_running else []:
				if n.is_processing_input():
					n.set_process_input(false)
					_muted.append(n)
		return
	_was_paused = get_tree().paused
	for top in get_tree().root.get_children():
		if top == self or top in keep_running:
			continue
		for n: Node in [top] + top.find_children("*", "", true, false):
			if n.process_mode == Node.PROCESS_MODE_ALWAYS:
				n.process_mode = Node.PROCESS_MODE_PAUSABLE
				_frozen.append(n)
	get_tree().paused = true


## A pixel-art game draws everything at a tiny size, too coarse for words. It's drawn at the
## window's own size while this window is open. (The game is out of sight behind it.)
func _sharpen() -> void:
	var root := get_tree().root
	if root.content_scale_mode == Window.CONTENT_SCALE_MODE_VIEWPORT and root.content_scale_size.y < 720:
		_scale_was = root.content_scale_mode
		root.content_scale_mode = Window.CONTENT_SCALE_MODE_DISABLED


## The picture at a good size to draw on and to send.
func _fit(image: Image) -> Image:
	image.convert(Image.FORMAT_RGB8)
	var size := image.get_size()
	if size.x > PICTURE_WIDTH:
		image.resize(PICTURE_WIDTH, maxi(1, roundi(size.y * float(PICTURE_WIDTH) / size.x)), Image.INTERPOLATE_LANCZOS)
	elif size.x < 960:
		var times := ceili(960.0 / size.x)
		image.resize(size.x * times, size.y * times, Image.INTERPOLATE_NEAREST)
	return image


# --- Saving ------------------------------------------------------------------------------------

## Writes the report on this PC, closes the window and starts sending it. False if it wasn't saved.
func save() -> bool:
	var words := _text.text.strip_edges().left(8000)
	if words == "":
		_problem.text = "Say what's wrong first."
		_text.grab_focus()
		return false
	var id := new_id()
	var place := waiting_dir.path_join(id)
	var error := DirAccess.make_dir_recursive_absolute(place)
	if error == OK:
		error = _picture.finished().save_jpg(place.path_join("screenshot.jpg"), 0.88)
	for name: String in _files if error == OK else {}:
		error = _write(place.path_join(name), _files[name])
	if error == OK:
		# Last: a folder with a report.md is complete.
		var report := "# Bug (not sent yet)\n\nStatus: open\n\n%s\n\n![](screenshot.jpg)\n\n## What was going on\n\n%s" % [words, _facts]
		error = _write(place.path_join("report.md"), report.to_utf8_buffer())
	if error != OK:
		_remove(place)
		_problem.text = "Couldn't save the report (%s)." % error_string(error)
		return false
	close()
	saved.emit()
	_tell("Report saved. Thanks!")
	send_waiting()
	return true


static func new_id() -> String:
	return Crypto.new().generate_random_bytes(16).hex_encode()


static func _write(path: String, data: PackedByteArray) -> Error:
	var file := FileAccess.open(path, FileAccess.WRITE)
	if file == null:
		return FileAccess.get_open_error()
	file.store_buffer(data)
	file.flush()
	var error := file.get_error()
	file.close()
	return error


static func _remove(place: String) -> void:
	for name in DirAccess.get_files_at(place):
		DirAccess.remove_absolute(place.path_join(name))
	DirAccess.remove_absolute(place)


func _tell(words: String) -> void:
	if is_instance_valid(_saved):
		_saved.queue_free()
	var u := _unit()
	_saved = _label(words, maxf(22 * u, 8.0), Color("#8fe3a5"))
	_saved.add_theme_constant_override("outline_size", maxi(2, int(8 * u)))
	_saved.add_theme_color_override("font_outline_color", Color.BLACK)
	_layer.add_child(_saved)
	_saved.set_anchors_and_offsets_preset(Control.PRESET_CENTER_TOP, Control.PRESET_MODE_MINSIZE, int(20 * u))
	_saved.grow_horizontal = Control.GROW_DIRECTION_BOTH
	# The label's own tween, so nothing's left waiting when the next message replaces it.
	var gone := _saved.create_tween().set_pause_mode(Tween.TWEEN_PAUSE_PROCESS)
	gone.tween_interval(3.5)
	gone.tween_callback(_saved.queue_free)


# --- Sending -----------------------------------------------------------------------------------

## Sends the reports waiting on this PC, in the background.
func send_waiting() -> void:
	if _sending:
		_send_again = true
		return
	_sending = true
	var numbers: Array[int] = []
	if not waiting().is_empty() and studio_root != "" and not OS.has_feature("web"):
		# A network drive that's switched off can take a long time to say so.
		_thread = Thread.new()
		_thread.start(_send_on_network)
		while _thread.is_alive():
			await get_tree().process_frame
		numbers = _thread.wait_to_finish()
		_thread = null
	var online := 0
	for id in waiting() if inbox_url != "" else PackedStringArray():
		var answer := await _send_online(id)
		if answer == OK:
			online += 1
		elif answer != ERR_INVALID_DATA:  # No connection, or it wants us to wait: later.
			break
	_sending = false
	if _send_again:
		_send_again = false
		send_waiting()
	elif not is_open:
		var total := numbers.size() + online
		if total == 1:
			_tell(("Bug %d sent. Thanks!" % numbers[0]) if online == 0 else "Bug report sent. Thanks!")
		elif total > 1:
			_tell("%d bug reports sent. Thanks!" % total)
		elif not waiting().is_empty():
			_tell("Bug report saved. It's sent the next time you play online.")
	sent.emit(numbers.size(), online)


## The reports not sent yet, oldest first.
func waiting() -> PackedStringArray:
	var found: Array[String] = []
	for name in DirAccess.get_directories_at(waiting_dir) if DirAccess.dir_exists_absolute(waiting_dir) else PackedStringArray():
		if FileAccess.file_exists(waiting_dir.path_join(name).path_join("report.md")):
			found.append(name)
	found.sort_custom(func(a: String, b: String) -> bool:
		return FileAccess.get_modified_time(waiting_dir.path_join(a).path_join("report.md")) < FileAccess.get_modified_time(waiting_dir.path_join(b).path_join("report.md")))
	return PackedStringArray(found)


## This game's folder on the studio's network, or "" if this PC isn't on it. The studio's own
## folder must be there already; the game's is made if it's missing.
func network_dir() -> String:
	if studio_root == "" or folder == "" or not DirAccess.dir_exists_absolute(studio_root):
		return ""
	return studio_root.path_join(folder).path_join("Bug reports")


## (On the thread.) The numbers the reports got.
func _send_on_network() -> Array[int]:
	var numbers: Array[int] = []
	var to := network_dir()
	for id in waiting() if to != "" else PackedStringArray():
		var number := deliver(waiting_dir.path_join(id), to)
		if number == 0:
			break
		numbers.append(number)
	return numbers


## Moves one report into `to` under the next free number, which it returns (0 if it couldn't).
## Making the folder claims the number, so two PCs never get the same one, and report.md is
## copied last, so a folder that has it is complete.
static func deliver(from: String, to: String) -> int:
	if DirAccess.make_dir_recursive_absolute(to) != OK:
		return 0
	var number := 1
	for name in DirAccess.get_directories_at(to):
		number = maxi(number, name.to_int() + 1 if name.is_valid_int() else 0)
	var error := ERR_ALREADY_EXISTS
	var place := ""
	for i in 50:
		place = to.path_join("%03d" % number)
		error = DirAccess.make_dir_absolute(place)
		if error != ERR_ALREADY_EXISTS:
			break
		number += 1
	if error != OK:
		return 0
	for name in DirAccess.get_files_at(from):
		if error == OK and name != "report.md":
			error = _write(place.path_join(name), FileAccess.get_file_as_bytes(from.path_join(name)))
	if error == OK:
		var words := FileAccess.get_file_as_string(from.path_join("report.md"))
		error = ERR_FILE_CANT_READ if words == "" else _write(place.path_join("report.md"), ("# Bug %d%s" % [number, words.substr(words.find("\n"))]).to_utf8_buffer())
	# Keep whichever copy is whole.
	_remove(from if error == OK else place)
	return number if error == OK else 0


## OK: it's there, and gone from this PC. ERR_INVALID_DATA: the inbox will never take this one,
## so it's put aside. Anything else: try again later.
func _send_online(id: String) -> Error:
	var place := waiting_dir.path_join(id)
	var line := "bug-" + new_id()
	var body := PackedByteArray()
	var fields := {"id": id, "game": folder, "report": FileAccess.get_file_as_string(place.path_join("report.md"))}
	for name: String in fields:
		body.append_array(("--%s\r\nContent-Disposition: form-data; name=\"%s\"\r\n\r\n%s\r\n" % [line, name, fields[name]]).to_utf8_buffer())
	for name in DirAccess.get_files_at(place):
		if name != "report.md":
			body.append_array(("--%s\r\nContent-Disposition: form-data; name=\"file\"; filename=\"%s\"\r\nContent-Type: application/octet-stream\r\n\r\n" % [line, name]).to_utf8_buffer())
			body.append_array(FileAccess.get_file_as_bytes(place.path_join(name)))
			body.append_array("\r\n".to_utf8_buffer())
	body.append_array(("--%s--\r\n" % line).to_utf8_buffer())
	var error := _http.request_raw(inbox_url + "/v1/reports", ["Content-Type: multipart/form-data; boundary=" + line], HTTPClient.METHOD_POST, body)
	if error != OK:
		return error
	var answer: Array = await _http.request_completed
	var code: int = answer[1]
	if answer[0] != HTTPRequest.RESULT_SUCCESS:
		return ERR_CANT_CONNECT
	if code in [200, 201]:
		_remove(place)
		return OK
	if code in [400, 413]:
		push_warning("The bug report inbox refused a report (%d): %s" % [code, (answer[3] as PackedByteArray).get_string_from_utf8()])
		var aside := waiting_dir.get_base_dir().path_join("refused")
		DirAccess.make_dir_recursive_absolute(aside)
		DirAccess.rename_absolute(place, aside.path_join(id))
		return ERR_INVALID_DATA
	return ERR_BUSY


# --- What was going on ----------------------------------------------------------------------------

## Everything that helps find the bug again, as a list in Markdown.
func describe() -> String:
	var lines: Array[String] = []
	var add := func(title: String, value: Variant) -> void:
		var words := str(value).replace("\n", " ").strip_edges()
		if words != "":
			lines.append("- %s: %s" % [title, words])
	add.call("Reported by", player_name)
	add.call("When", Time.get_datetime_string_from_system(false, true))
	add.call("Build", build_name())
	var scene := get_tree().current_scene
	if scene:
		add.call("Scene", scene.scene_file_path if scene.scene_file_path != "" else str(scene.name))
	if describe_with.is_valid():
		var more: Variant = describe_with.call()
		if more is Dictionary:
			for title: Variant in more:
				add.call(str(title), more[title])
		else:
			add.call("Details", more)
	var camera_3d := get_viewport().get_camera_3d()
	var camera_2d := get_viewport().get_camera_2d()
	if camera_3d:
		var at := camera_3d.global_position
		add.call("Camera at", "(%.1f, %.1f, %.1f), facing %d°" % [at.x, at.y, at.z, posmod(roundi(camera_3d.global_rotation_degrees.y), 360)])
	elif camera_2d:
		add.call("Camera at", "(%.0f, %.0f)" % [camera_2d.global_position.x, camera_2d.global_position.y])
	add.call("Running for", "%d minutes" % (Time.get_ticks_msec() / 60000))
	add.call("Display", "%s, %d FPS" % [DisplayServer.window_get_size(), Engine.get_frames_per_second()])
	add.call("Device", "%s %s, %s, %s" % [OS.get_name(), OS.get_version(), RenderingServer.get_video_adapter_name(), ProjectSettings.get_setting("rendering/renderer/rendering_method", "")])
	add.call("Engine", "Godot " + str(Engine.get_version_info()["string"]))
	var errors := recent_errors()
	if errors != "":
		lines.append("\n## Errors in the log\n\n```\n%s\n```" % errors.replace("```", "'''"))
	return without_user_folder("\n".join(lines) + "\n").left(50_000)


func _attachments() -> Dictionary:
	var found := {}
	var given: Variant = attach_with.call() if attach_with.is_valid() else {}
	if not given is Dictionary:
		return found
	var allowed := RegEx.create_from_string("^[A-Za-z0-9][A-Za-z0-9_-]{0,40}\\.(jpg|png|txt|log|json|sav|save|dat)$")
	for name: Variant in given:
		var data: Variant = given[name]
		if data is String:
			data = (data as String).to_utf8_buffer()
		if not data is PackedByteArray or allowed.search(str(name)) == null or str(name).get_basename() == "screenshot":
			push_warning("Bug report: can't attach \"%s\"" % name)
		elif (data as PackedByteArray).size() > MAX_FILE or found.size() >= MAX_FILES:
			push_warning("Bug report: \"%s\" is too much to attach" % name)
		else:
			found[str(name)] = data
	return found


## File paths can have the account's name in them, which is often a real name.
static func without_user_folder(text: String) -> String:
	text = RegEx.create_from_string("(?i)([a-z]:[\\\\/]+users[\\\\/]+)[^\\\\/\\r\\n\"']+").sub(text, "$1(someone)", true)
	return RegEx.create_from_string("(/(?:home|Users)/)[^/\\s\"']+").sub(text, "$1(someone)", true)


## What the folder on the network can be called.
static func clean_name(name: String) -> String:
	var clean := RegEx.create_from_string("[^\\p{L}\\p{N} '&!,_-]+").sub(name, "", true)
	return RegEx.create_from_string("\\s+").sub(clean, " ", true).left(60).strip_edges()


## The version in the project settings, with the commit: from version.txt next to the game, if
## the build has one ("Commit: ..." or just a line), or from git when it's run from the editor.
func build_name() -> String:
	var version := str(ProjectSettings.get_setting("application/config/version", ""))
	var commit := ""
	if OS.has_feature("editor"):
		var out := []
		OS.execute("git", ["-C", ProjectSettings.globalize_path("res://"), "log", "-1", "--format=%h %s"], out)
		commit = "from source, after " + (str(out[0]).strip_edges() if not out.is_empty() and str(out[0]).strip_edges() != "" else "?")
	else:
		var path := OS.get_executable_path().get_base_dir().path_join("version.txt")
		var text := FileAccess.get_file_as_string(path).strip_edges() if FileAccess.file_exists(path) else ""
		commit = text.get_slice("\n", 0).left(120).strip_edges()
		for line in text.split("\n"):
			if line.begins_with("Commit:"):
				commit = line.trim_prefix("Commit:").strip_edges()
	return ", ".join([version, commit].filter(func(s: String) -> bool: return s != "")) + ("" if not OS.is_debug_build() or OS.has_feature("editor") else " (debug build)")


## The last errors and warnings in the log of this session, with where each came from.
func recent_errors() -> String:
	var path := str(ProjectSettings.get_setting("debug/file_logging/log_path", "user://logs/godot.log"))
	if DisplayServer.get_name() == "headless":
		return ""
	var file := FileAccess.open(path, FileAccess.READ)
	if file == null:
		return ""
	file.seek(maxi(0, file.get_length() - 200_000))
	var lines := file.get_buffer(200_000).get_string_from_utf8().split("\n")
	var found: Array[String] = []
	for i in lines.size():
		if lines[i].contains("ERROR:") or lines[i].begins_with("WARNING:"):
			found.append(lines[i].strip_edges() + (("\n" + lines[i + 1].rstrip(" \r")) if i + 1 < lines.size() and lines[i + 1].contains("at:") else ""))
	return "\n".join(found.slice(-15))


# --- The window --------------------------------------------------------------------------------

## How big things are, so the window looks the same whatever size the game is drawn at.
func _unit() -> float:
	var size := get_viewport().get_visible_rect().size
	var needs := Vector2(540, 960) if _is_tall() else Vector2(960, 845)
	return maxf(minf(size.x / needs.x, size.y / needs.y), 0.05)


func _is_tall() -> bool:
	var size := get_viewport().get_visible_rect().size
	return size.y > size.x


func _label(words: String, size: float, color: Color) -> Label:
	var l := Label.new()
	l.text = words
	l.add_theme_font_override("font", ThemeDB.fallback_font)
	l.add_theme_font_size_override("font_size", maxi(1, roundi(size)))
	l.add_theme_color_override("font_color", color)
	return l


static func _box(color: Color, round_by: float, side: float, top: float) -> StyleBoxFlat:
	var s := StyleBoxFlat.new()
	s.bg_color = color
	s.set_corner_radius_all(int(round_by))
	s.content_margin_left = side
	s.content_margin_right = side
	s.content_margin_top = top
	s.content_margin_bottom = top
	return s


func _button(words: String, color: Color, u: float, pressed: Callable) -> Button:
	var b := Button.new()
	b.text = words
	b.add_theme_font_override("font", ThemeDB.fallback_font)
	b.add_theme_font_size_override("font_size", maxi(1, roundi(18 * u)))
	for state: String in ["normal", "hover", "pressed", "focus"]:
		var look := _box(color.lightened(0.12) if state == "hover" else color.darkened(0.15) if state == "pressed" else color, 6 * u, 16 * u, 8 * u)
		if state == "focus":
			look.draw_center = false
			look.set_border_width_all(maxi(1, int(2 * u)))
			look.border_color = Color.WHITE
		b.add_theme_stylebox_override(state, look)
	for state: String in ["font_color", "font_hover_color", "font_pressed_color", "font_focus_color"]:
		b.add_theme_color_override(state, Color.WHITE)
	b.pressed.connect(pressed)
	return b


## Built afresh each time, with its own look, so the game's theme can't make it unreadable.
func _build() -> void:
	var u := _unit()
	_shade = ColorRect.new()
	_shade.color = Color(0, 0, 0, 0.7) if _scale_was < 0 else Color.BLACK
	_shade.set_anchors_preset(Control.PRESET_FULL_RECT)
	_shade.theme = Theme.new()
	_layer.add_child(_shade)
	var wide := 480.0 if _is_tall() else 900.0
	var window := PanelContainer.new()
	window.add_theme_stylebox_override("panel", _box(Color(0.07, 0.09, 0.13, 0.98), 12 * u, 22 * u, 14 * u))
	_shade.add_child(window)
	var box := VBoxContainer.new()
	box.add_theme_constant_override("separation", int(8 * u))
	window.add_child(box)
	box.add_child(_label("What's wrong?", 26 * u, Color.WHITE))
	box.add_child(_label("You can draw on the picture to show where.", 15 * u, Color(1, 1, 1, 0.75)))
	_picture = Picture.new()
	_picture.custom_minimum_size = Vector2(wide, 560 if _is_tall() else 506) * u
	_picture.mouse_default_cursor_shape = Control.CURSOR_CROSS
	box.add_child(_picture)
	_text = TextEdit.new()
	_text.placeholder_text = "What happened, and what should have happened?"
	_text.wrap_mode = TextEdit.LINE_WRAPPING_BOUNDARY
	_text.custom_minimum_size = Vector2(wide, 84) * u
	_text.add_theme_font_override("font", ThemeDB.fallback_font)
	_text.add_theme_font_size_override("font_size", maxi(1, roundi(19 * u)))
	_text.add_theme_color_override("font_color", Color.WHITE)
	_text.add_theme_color_override("font_placeholder_color", Color(1, 1, 1, 0.55))
	for state: String in ["normal", "focus"]:
		_text.add_theme_stylebox_override(state, _box(Color(0.15, 0.18, 0.24), 6 * u, 10 * u, 8 * u))
	box.add_child(_text)
	var sent_with := "Sent to %s: your words, this picture%s, and details about the game and this device." % [studio, ", your player name" if player_name != "" else ""]
	box.add_child(_label(sent_with, 15 * u, Color(1, 1, 1, 0.75)))
	(box.get_child(-1) as Label).autowrap_mode = TextServer.AUTOWRAP_WORD
	(box.get_child(-1) as Label).custom_minimum_size.x = wide * u
	var row := HFlowContainer.new()
	row.add_theme_constant_override("h_separation", int(10 * u))
	row.add_theme_constant_override("v_separation", int(8 * u))
	box.add_child(row)
	row.add_child(_button("Send the report  (Enter)", Color("#2f7a49"), u, save))
	row.add_child(_button("Cancel  (Esc)", Color("#3a4456"), u, close))
	row.add_child(_button("Erase the drawing", Color("#3a4456"), u, func() -> void: _picture.erase()))
	_problem = _label("", 17 * u, Color("#ffb35c"))
	_problem.custom_minimum_size.y = 24 * u
	box.add_child(_problem)
	window.set_anchors_and_offsets_preset(Control.PRESET_CENTER)
	window.grow_horizontal = Control.GROW_DIRECTION_BOTH
	window.grow_vertical = Control.GROW_DIRECTION_BOTH


## The screenshot, with a red pen.
class Picture extends Control:
	var image: Image
	var strokes: Array[PackedVector2Array] = []  # In image pixels.
	var _texture: ImageTexture
	var _drawing := false

	func start(shot: Image) -> void:
		image = shot
		_texture = ImageTexture.create_from_image(shot)
		erase()

	func erase() -> void:
		strokes.clear()
		_drawing = false
		queue_redraw()

	func pen_width() -> float:
		return maxf(3.0, image.get_width() / 270.0)

	## Where the picture is in this control (its shape is kept).
	func frame() -> Rect2:
		var pixels := Vector2(image.get_size())
		var fit := pixels * minf(size.x / pixels.x, size.y / pixels.y)
		return Rect2((size - fit) * 0.5, fit)

	func _gui_input(event: InputEvent) -> void:
		if image == null:
			return
		if event is InputEventMouseButton and (event as InputEventMouseButton).button_index == MOUSE_BUTTON_LEFT:
			_drawing = (event as InputEventMouseButton).pressed
			if _drawing:
				strokes.append(PackedVector2Array())
				add_point((event as InputEventMouseButton).position)
			accept_event()
		elif event is InputEventMouseMotion and _drawing:
			add_point((event as InputEventMouseMotion).position)
			accept_event()

	func add_point(at: Vector2) -> void:
		var area := frame()
		var pixel := (at - area.position) / area.size * Vector2(image.get_size())
		strokes[-1].append(pixel.clamp(Vector2.ZERO, Vector2(image.get_size() - Vector2i.ONE)))
		queue_redraw()

	func _draw() -> void:
		if image == null:
			return
		var area := frame()
		draw_texture_rect(_texture, area, false)
		var shrink := area.size.x / image.get_width()
		var width := maxf(pen_width() * shrink, 1.5)
		for s in strokes:
			for i in s.size():
				draw_circle(area.position + s[i] * shrink, width * 0.5, PEN)
				if i > 0:
					draw_line(area.position + s[i - 1] * shrink, area.position + s[i] * shrink, PEN, width)

	## The screenshot with the drawing on it.
	func finished() -> Image:
		var out := image.duplicate() as Image
		var dot := Vector2i.ONE * int(pen_width())
		for s in strokes:
			for i in s.size():
				var from := s[maxi(i - 1, 0)]
				var steps := maxi(ceili(from.distance_to(s[i]) / 2.0), 1)
				for k in steps + 1:
					out.fill_rect(Rect2i(Vector2i(from.lerp(s[i], float(k) / steps)) - dot / 2, dot), PEN)
		return out
