using SoftwareWorker.BYO.SDK.Model;
using SoftwareWorker.BYO.SDK.Model.Enums;

namespace SoftwareWorker.BYO.SDK.Services
{
    public static class WorkflowExecutionService
    {
        /// <summary>
        /// Builds a display string for a workflow suitable for selection prompts.
        /// </summary>
        /// <param name="workflow">The workflow to build the display string for.</param>
        /// <returns>A formatted display string.</returns>
        public static string BuildDisplayString(Workflow workflow)
        {
            return workflow.Name;
        }

        /// <summary>
        /// Executes all steps of a workflow in sequence.
        /// </summary>
        /// <param name="workflow">The workflow to execute.</param>
        /// <returns>True if the workflow completed successfully, false if interrupted.</returns>
        public static async Task<bool> ExecuteWorkflowAsync(Workflow workflow)
        {
            if (workflow.Steps.Count == 0)
            {
                UserInterfaceService.ShowError("No steps found in this pipeline.");
                return false;
            }

            UserInterfaceService.ShowGreen($"Executing pipeline '{workflow.Name}' with {workflow.Steps.Count} step(s)...");
            UserInterfaceService.WriteLine();

            foreach (var step in workflow.Steps)
            {
                UserInterfaceService.WriteLine();
                var shouldContinue = await ExecuteStepAsync(step);

                if (!shouldContinue)
                {
                    UserInterfaceService.ShowWarning("Pipeline execution interrupted by user.");
                    return false;
                }
            }

            return true;
        }

        /// <summary>
        /// Executes a single workflow step based on its type.
        /// </summary>
        /// <param name="step">The step to execute.</param>
        /// <returns>True if execution should continue, false to interrupt.</returns>
        public static async Task<bool> ExecuteStepAsync(WorkflowStep step)
        {
            switch (step.StepType)
            {
                case WorkflowStepTypeEnum.Message:
                    ExecuteMessageStep(step);
                    return true;

                case WorkflowStepTypeEnum.YesNoQuestion:
                    return ExecuteYesNoQuestion(step);

                case WorkflowStepTypeEnum.InputAsSetting:
                    ExecuteInputAsSetting(step);
                    return true;

                case WorkflowStepTypeEnum.InputAsSecret:
                    ExecuteInputAsSecret(step);
                    return true;

                case WorkflowStepTypeEnum.ExecuteCommand:
                    await ExecuteCommandStep(step);
                    return true;

                default:
                    UserInterfaceService.ShowError($"Unknown step type: {step.StepType}");
                    return true;
            }
        }

        private static void ExecuteMessageStep(WorkflowStep step)
        {
            if (string.IsNullOrEmpty(step.Prompt))
            {
                return;
            }

            var message = step.Prompt;

            switch (step.Color)
            {
                case MessageColorEnum.Red:
                    UserInterfaceService.ShowRed(message);
                    break;
                case MessageColorEnum.Yellow:
                    UserInterfaceService.ShowYellow(message);
                    break;
                case MessageColorEnum.Blue:
                    UserInterfaceService.ShowBlue(message);
                    break;
                case MessageColorEnum.Green:
                    UserInterfaceService.ShowGreen(message);
                    break;
                case MessageColorEnum.Cyan:
                    UserInterfaceService.ShowCyan(message);
                    break;
                case MessageColorEnum.Grey:
                    UserInterfaceService.ShowGrey(message);
                    break;
                case MessageColorEnum.Default:
                default:
                    UserInterfaceService.WriteLine(message);
                    break;
            }

            if (step.WaitForEnter)
            {
                UserInterfaceService.WaitForEnter();
            }
        }

        private static bool ExecuteYesNoQuestion(WorkflowStep step)
        {
            if (string.IsNullOrEmpty(step.Prompt))
            {
                UserInterfaceService.ShowError("Yes/No question has no prompt configured.");
                return true;
            }

            var answer = UserInterfaceService.AskYesNo(step.Prompt);

            if (!answer && step.InterruptOnNo)
            {
                return false; // Interrupt the flow
            }

            return true;
        }

        private static void ExecuteInputAsSetting(WorkflowStep step)
        {
            if (string.IsNullOrEmpty(step.Prompt) || string.IsNullOrEmpty(step.StorageKey))
            {
                UserInterfaceService.ShowError("Input step has no prompt or storage key configured.");
                return;
            }

            var input = UserInterfaceService.AskInput(step.Prompt);
            SettingsService.Update(step.StorageKey, input);
            UserInterfaceService.ShowSuccess($"Saved to settings as '{step.StorageKey}'");
        }

        private static void ExecuteInputAsSecret(WorkflowStep step)
        {
            if (string.IsNullOrEmpty(step.Prompt) || string.IsNullOrEmpty(step.StorageKey))
            {
                UserInterfaceService.ShowError("Secret input step has no prompt or storage key configured.");
                return;
            }

            var input = UserInterfaceService.AskSecret(step.Prompt);
            SecretsService.Update(step.StorageKey, input);
            UserInterfaceService.ShowSuccess($"Saved to secrets as '{step.StorageKey}'");
        }

        private static async Task ExecuteCommandStep(WorkflowStep step)
        {
            if (!string.IsNullOrEmpty(step.CommandName))
            {
                var allCommands = CommandService.GetList();
                var command = allCommands.FirstOrDefault(c =>
                    c.Name.Equals(step.CommandName, StringComparison.OrdinalIgnoreCase));

                if (command == null)
                {
                    UserInterfaceService.ShowError($"Command '{step.CommandName}' not found.");
                    return;
                }

                var resolvedSavedExecutable = TokenService.ResolveTokensFor($"Command '{command.Name}'", command.Executable);

                TerminalService.Run(
                    resolvedSavedExecutable,
                    command.Directory,
                    shell: command.Shell,
                    runAsync: step.RunAsync);

                await Task.CompletedTask;
                return;
            }

            if (string.IsNullOrEmpty(step.CommandExecutable))
            {
                UserInterfaceService.ShowError("Execute command step has no command configured.");
                return;
            }

            var resolvedExecutable = TokenService.ResolveTokensFor("A pipeline step's command", step.CommandExecutable);

            TerminalService.Run(
                resolvedExecutable,
                step.CommandDirectory,
                shell: step.CommandShell,
                runAsync: step.RunAsync);

            await Task.CompletedTask;
        }
    }
}
