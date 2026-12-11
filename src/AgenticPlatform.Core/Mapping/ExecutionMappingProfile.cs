using AgenticPlatform.Core.DTOs.Executions;
using AgenticPlatform.Core.Entities;
using AutoMapper;

namespace AgenticPlatform.Core.Mapping;

public sealed class ExecutionMappingProfile : Profile
{
    public ExecutionMappingProfile()
    {
        CreateMap<Execution, ExecutionDto>()
            .ForMember(dto => dto.CanRetryModel, member => member.MapFrom(execution =>
                execution.Status == Enums.ExecutionStatus.Failed && execution.ModelRetryStateJson != null));
        CreateMap<ExecutionLog, ExecutionLogDto>();
    }
}
