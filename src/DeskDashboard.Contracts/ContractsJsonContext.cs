using System.Text.Json;
using System.Text.Json.Serialization;

namespace DeskDashboard.Contracts;

/// <summary>
/// Source-generated JSON for everything on the wire: camelCase, enums as strings (so a new enum value on one side is
/// readable in logs and fails clearly on the other). Use <see cref="Default"/>'s options for HTTP and the hub.
/// </summary>
[JsonSourceGenerationOptions(JsonSerializerDefaults.Web, UseStringEnumConverter = true)]
[JsonSerializable(typeof(KvmReport))]
[JsonSerializable(typeof(AgentPackageInfo))]
[JsonSerializable(typeof(AgentNameDto))]
[JsonSerializable(typeof(CalendarDto))]
[JsonSerializable(typeof(KvmStateDto))]
[JsonSerializable(typeof(SwitchResult))]
[JsonSerializable(typeof(AudioStateDto))]
[JsonSerializable(typeof(LauncherListDto))]
[JsonSerializable(typeof(IconDto))]
[JsonSerializable(typeof(CommandResult))]
[JsonSerializable(typeof(ActiveProfileDto))]
[JsonSerializable(typeof(SlackNotificationDto))]
[JsonSerializable(typeof(SlackSummaryDto))]
[JsonSerializable(typeof(ClaudeUsageDto))]
public sealed partial class ContractsJsonContext : JsonSerializerContext;
