## graphify

Graphify is installed for this project. Its skill is in `.agents/skills/graphify/`.

When the user asks to build or update the knowledge graph, use the Graphify skill. Once `graphify-out/graph.json` exists, use Graphify queries for codebase questions.

On this Windows environment, invoke Graphify through `py -3.14 -m graphify` (the `graphify.exe` launcher is blocked by application control). After code changes, update an existing graph with `py -3.14 -m graphify update .`.
