// Verify dependency order for a group of frontend services. Model partial availability without changing
// real containers.

using System.Text.Json;

namespace AIControlPanel.Services;

// Only explicitly registered services can be controlled. Compose may add
// edges between them but must never silently expand the group's scope.
internal sealed record ShellGroup(string Id, string Name, string[] Services)
{
    public static readonly ShellGroup LibreChat = new("shell-librechat", "LibreChat",
        ["mongodb", "meilisearch", "vectordb", "rag_api", "api", "admin-panel"]);

    public bool Contains(string moduleId) => HostConfiguration.DockerModules
        .Any(m => m.Id == moduleId && Services.Contains(m.Service));

    // Generate a start or stop plan for services based on their dependencies and current states.
    public string[] Plan(bool start, string config, Dictionary<string,string> states, string? single = null)
    {
        using var document = JsonDocument.Parse(config);
        var graph = document.RootElement.GetProperty("services").EnumerateObject()
            .ToDictionary(p => p.Name, p => p.Value.TryGetProperty("depends_on", out var deps)
                ? deps.EnumerateObject().Select(d => d.Name).ToHashSet() : new HashSet<string>());
        if (Id == LibreChat.Id) foreach (var m in HostConfiguration.DockerModules)
            if (graph.TryGetValue(m.Service, out var edges)) edges.UnionWith(m.StartDependencies);

        var order = new List<string>();
        var visiting = new HashSet<string>();
        // Traverse service dependencies to detect cycles and build a topological order.
        void Visit(string service)
        {
            if (order.Contains(service)) return;
            if (!Services.Contains(service) || !graph.TryGetValue(service, out var edges))
                throw new InvalidOperationException($"Проверьте состав группы {Name} и конфигурацию Compose · {service}.");
            if (!visiting.Add(service))
                throw new InvalidOperationException($"Циклическая зависимость · {service}.");
            foreach (var dep in edges.OrderBy(dep => Array.IndexOf(Services, dep))) Visit(dep);
            visiting.Remove(service);
            order.Add(service);
        }
        if (single != null) Visit(single);
        else foreach (var service in Services) Visit(service);

        if (!start)
        {
            if (single != null) order = [single];
            order.Reverse();
            foreach (var (consumer, edges) in graph)
                if (!order.Contains(consumer) && edges.Overlaps(order) &&
                    states.TryGetValue(consumer, out var state) && state is not ("exited" or "created"))
                    throw new InvalidOperationException($"Сначала остановите {consumer}. Он использует {string.Join(", ", edges.Intersect(order))}.");
        }
        var steps = new List<string>();
        foreach (var service in order)
        {
            if (!states.TryGetValue(service, out var state))
            {
                if (!start) continue;
                throw new InvalidOperationException($"Контейнер {service} не найден. Сначала создайте контейнер в проекте Compose.");
            }
            if (state=="restarting")
            {
                if (start) throw new InvalidOperationException($"{service} · Docker перезапускает контейнер. Проверьте журнал или остановите группу.");
                steps.Add(service);
                continue;
            }
            if (state is not ("running" or "exited" or "created"))
                throw new InvalidOperationException($"Проверьте состояние {service} · {state}.");
            if (start != (state == "running")) steps.Add(service);
        }
        return steps.ToArray();
    }
}

internal sealed partial class StackManager
{
    // Parse Docker Compose container states from JSON output and map them to service names.
    private async Task<Dictionary<string,string>> GroupStatesAsync(CancellationToken token)
    {
        var result = await ProfileComposeAsync(["ps", "--all", "--format", "json"], token);
        EnsureCommandSucceeded(result, "Проверка контейнеров");
        var states = new Dictionary<string,string>();
        foreach (var item in ParseJsonRecords(result.StandardOutput, strict: true))
        {
            var service = item.GetProperty("Service").GetString()!;
            if (!states.TryAdd(service, item.GetProperty("State").GetString() ?? "unknown"))
                throw new InvalidOperationException($"У сервиса {service} несколько контейнеров. Проверьте проект Compose.");
        }
        return states;
    }

    // Generate a plan to start or stop services using the Compose configuration and current states.
    internal async Task<string[]> PlanShellAsync(bool start, CancellationToken token, string? single = null)
    {
        var config = await ProfileComposeAsync(["config", "--format", "json"], token);
        if (!config.Succeeded) throw new InvalidOperationException("Не удалось проверить зависимости Compose. Проверьте настройки оболочки.");
        return Profile.Group.Plan(start, config.StandardOutput, await GroupStatesAsync(token), single);
    }

    // Explain why a service failed to start, including potential incompatibility with the engine.
    private async Task<string> ExplainStartFailureAsync(string service,string? state,CancellationToken token)
    {
        var reason = $"Состояние {state ?? "неизвестно"}. Проверьте журнал контейнера.";
        if (Profile.Libre && service=="meilisearch")
        {
            var tail=await ProfileComposeAsync(["logs","--no-color","--tail","20",service],token);
            if (tail.CombinedOutput.Contains("incompatible with your current engine version",StringComparison.OrdinalIgnoreCase))
                reason="Версия базы Meilisearch несовместима с движком. Панель не выполняет миграцию.";
        }
        return $"{service} · {reason} Запуск прерван. Для завершения уже запущенных служб остановите группу.";
    }

    // Execute a start or stop plan for a service group and report the outcome to the user.
    private async Task<string> ControlShellAsync(bool start, CancellationToken token, string? single = null)
    {
        var group = Profile.Group;
        var plan = await PlanShellAsync(start, token, single);
        var target = single ?? group.Name;
        if (plan.Length == 0) return $"{target} · изменений не требуется.";
        var verb = start ? "start" : "stop";
        for (int i = 0; i < plan.Length; i++)
        {
            var service = plan[i];
            EngineOutput?.Invoke(group.Name, $"{i+1}/{plan.Length} · {verb} · {service}");
            var result = await ProfileComposeAsync([verb, service], token);
            EnsureCommandSucceeded(result, $"{target} · {service} · выполнено {i}/{plan.Length}");
            if (start) await Task.Delay(750,token);
            var states = await GroupStatesAsync(token);
            if (start)
            {
                foreach (var started in plan.Take(i+1))
                {
                    if (states.GetValueOrDefault(started)=="running") continue;
                    throw new InvalidOperationException(await ExplainStartFailureAsync(started,states.GetValueOrDefault(started),token));
                }
            }
            var state = states.GetValueOrDefault(service);
            if (!start && state is not ("exited" or "created"))
                throw new InvalidOperationException($"{service} · состояние {state ?? "неизвестно"}. Операция прервана.");
        }
        var remaining = await PlanShellAsync(start, token, single);
        if (remaining.Length > 0)
            throw new InvalidOperationException($"Состояние изменилось. Проверьте {string.Join(", ", remaining)}.");
        return start ? $"{target} · контейнеры запущены. Готовность API проверяется отдельно."
                     : $"{target} · остановлено контейнеров {plan.Length}. Данные сохранены.";
    }
}

