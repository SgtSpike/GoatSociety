@tool
extends EditorPlugin
## Only for turning the module on by hand (Project Settings > Plugins). install.ps1 does the same.


func _enable_plugin() -> void:
	add_autoload_singleton("BugReporter", "res://addons/bug_reporter/bug_reporter.gd")


func _disable_plugin() -> void:
	remove_autoload_singleton("BugReporter")
