using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Data.Workflow;
using FWO.Services.Workflow;
using System.Text.Json;

namespace FWO.Test
{
    internal static class StateMatrixConfigurationTestHelper
    {
        /// <summary>
        /// Answers the query of the active configuration of all task types with what the simulated connection answers to the
        /// query of each task type, so that a connection simulating the per task type query also simulates the other one, and
        /// every task type gets the phases it got with one query per task type.
        /// </summary>
        /// <param name="apiConnection">The simulated connection.</param>
        public static async Task<QueryResponseType> AnswerForAllTaskTypes<QueryResponseType>(ApiConnection apiConnection)
        {
            WorkflowConfiguration? merged = null;
            foreach (WfTaskType taskType in Enum.GetValues<WfTaskType>())
            {
                List<WorkflowConfiguration> configurations = await apiConnection.SendQueryAsync<List<WorkflowConfiguration>>(
                    RequestQueries.getActiveStateMatrixConfiguration, new { taskType = taskType.ToString() });
                if (configurations.Count != 1)
                {
                    return (QueryResponseType)(object)configurations;
                }
                merged ??= new()
                {
                    Id = configurations[0].Id,
                    Name = configurations[0].Name,
                    Description = configurations[0].Description,
                    IsActive = configurations[0].IsActive
                };
                merged.Phases.AddRange(configurations[0].Phases.Select(phase => new WorkflowConfigurationPhase
                {
                    TaskType = taskType.ToString(),
                    Phase = phase.Phase,
                    PhaseMatrixId = phase.PhaseMatrixId,
                    PhaseMatrix = phase.PhaseMatrix
                }));
            }
            return (QueryResponseType)(object)new List<WorkflowConfiguration> { merged! };
        }

        public static List<WorkflowConfiguration> FromLegacyJson(string json, WfTaskType taskType = WfTaskType.master)
        {
            GlobalStateMatrix source = JsonSerializer.Deserialize<GlobalStateMatrix>(json)
                ?? throw new JsonException("State matrix test data could not be parsed.");
            return FromGlobalMatrix(source, taskType);
        }

        public static List<WorkflowConfiguration> FromGlobalMatrix(GlobalStateMatrix source, WfTaskType taskType = WfTaskType.master)
        {
            WorkflowConfiguration configuration = new()
            {
                Id = 1,
                Name = "current",
                IsActive = true
            };

            foreach (WorkflowPhases phase in Enum.GetValues<WorkflowPhases>())
            {
                StateMatrix matrix = source.GlobalMatrix.GetValueOrDefault(phase) ?? new();
                int phaseId = (int)phase + 1;
                int transitionGroupId = 100 + phaseId;
                StateMatrixTransitionGroup transitionGroup = new()
                {
                    Id = transitionGroupId,
                    Name = $"current_{taskType}_{phase}_transitions",
                    Transitions = matrix.Matrix.SelectMany(entry => entry.Value.Select((target, sortOrder) => new StateMatrixTransition
                    {
                        FromStateId = entry.Key,
                        ToStateId = target,
                        SortOrder = sortOrder
                    })).ToList()
                };
                configuration.Phases.Add(new()
                {
                    TaskType = taskType.ToString(),
                    Phase = phase.ToString(),
                    PhaseMatrixId = phaseId,
                    PhaseMatrix = new()
                    {
                        Id = phaseId,
                        Name = $"current_{taskType}_{phase}",
                        Phase = phase.ToString(),
                        Active = matrix.Active,
                        LowestInputState = matrix.LowestInputState,
                        LowestStartState = matrix.LowestStartedState,
                        LowestEndState = matrix.LowestEndState,
                        VisibilityMode = matrix.VisibilityMode,
                        PromotionMode = matrix.PromotionMode,
                        DerivedStates = matrix.DerivedStates
                            .Where(entry => entry.Key != entry.Value)
                            .Select(entry => new StateMatrixDerivedState
                            {
                                FromStateId = entry.Key,
                                DerivedStateId = entry.Value
                            }).ToList(),
                        TransitionGroups =
                        [
                            new()
                            {
                                TransitionGroupId = transitionGroupId,
                                TransitionGroup = transitionGroup
                            }
                        ]
                    }
                });
            }
            return [configuration];
        }
    }
}
