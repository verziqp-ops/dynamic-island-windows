# Command plugins (preview)

In Atoll, open **Settings → Desktop → Command plugins → Add JSON**. The imported plugin is off by default; enable its checkbox. Press **Alt+Space** and type an action title or keyword. Choosing it opens its HTTPS address in your default browser. Refresh the list after editing a manifest. Disable it at any time in Settings. To remove it, disable it and delete its JSON file from `%APPDATA%\DynamicIsland\plugins`.

Example manifest:

```json
{
  "schemaVersion": 1,
  "id": "example.docs",
  "name": "Example documentation",
  "actions": [
    {
      "title": "Open example docs",
      "url": "https://example.org/docs",
      "keywords": ["docs", "help"]
    }
  ]
}
```

This initial format grants only `web.open` for HTTPS pages. It cannot run scripts, executables, assemblies, or modify Windows. Future executable or widget plugins need a separate permission model, process isolation, versioned SDK, and recovery behavior; JSON command plugins do not claim those capabilities.
