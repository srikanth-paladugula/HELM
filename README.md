# HELM 
>`Harness for Agent Execution & Lifecycle Management — an effective, production-ready durable harness for both short and long-running agents.`

HELM is a durable runtime for agentic AI — purpose-built to keep long-running
agents and multi-step workflows reliable across failures, restarts, and time.

Agents today are powerful but fragile: a crashed process, a network blip, or an
expired token can lose hours of work. HELM solves this by treating every agent
step as a durable, replayable event. State is persisted, progress is checkpointed,
and execution resumes exactly where it left off — automatically.

Whether your agents run for seconds or span days, HELM keeps them on course.

## Run it locally
New here? See **[LOCAL_DEVELOPMENT.md](LOCAL_DEVELOPMENT.md)** to go from a fresh clone to a running
backend + web client against local emulators (no Azure required). Quick start:

```pwsh
./scripts/local-up.ps1     # start emulators + build + launch API, Worker, and UI
./scripts/local-down.ps1   # stop everything
```

## Features
- **Durability**: Automatic state persistence and checkpointing ensure agents can recover from crashes, restarts, and transient failures without losing progress.
- **Scalability**: Designed to handle both short-lived and long-running agents, HELM can manage complex workflows that span hours or even days.
- **Flexibility**: Compatible with a wide range of agent frameworks and libraries, allowing you to integrate HELM into your existing AI infrastructure with ease.
- **Observability**: Built-in logging and monitoring tools provide insights into agent execution, making it easier to debug and optimize performance.
- **Extensibility**: Modular architecture allows developers to customize and extend HELM's functionality to suit specific use cases and requirements.
