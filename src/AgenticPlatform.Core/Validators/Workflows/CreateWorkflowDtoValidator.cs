using AgenticPlatform.Core.DTOs.Workflows;
using FluentValidation;

namespace AgenticPlatform.Core.Validators.Workflows;

public sealed class CreateWorkflowDtoValidator : AbstractValidator<CreateWorkflowDto>
{
    public CreateWorkflowDtoValidator()
    {
        RuleFor(request => request.Name)
            .NotEmpty()
            .MaximumLength(150);

        RuleFor(request => request.Description)
            .MaximumLength(1000);

        RuleFor(request => request.Status)
            .IsInEnum();

        RuleFor(request => request.Steps).NotNull()
            .Must(steps => steps is not null && steps.Count <= 40
                && steps.Select(step => step.Order).Distinct().Count() == steps.Count)
            .WithMessage("A workflow can have at most 40 initial steps with distinct orders.");
        RuleForEach(request => request.Steps)
            .SetValidator(new WorkflowSteps.CreateWorkflowStepDtoValidator());
    }
}
