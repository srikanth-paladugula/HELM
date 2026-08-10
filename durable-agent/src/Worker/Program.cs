// DurableAgent.Worker — Durable Task worker host (spec §8–§11).
// Registers App Configuration + shared infrastructure + telemetry, the Durable Task worker/client
// (Durable Task Scheduler backend), and the orchestrator/entities/activities.

using DurableAgent.Worker.Hosting;

var builder = Host.CreateApplicationBuilder(args);

builder.AddAgentWorker();

var host = builder.Build();
host.Run();

