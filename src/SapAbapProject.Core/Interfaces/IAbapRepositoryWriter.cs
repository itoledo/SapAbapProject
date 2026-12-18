using SapAbapProject.Core.Models;

namespace SapAbapProject.Core.Interfaces;

/// <summary>
/// Creates, changes, and deletes ABAP repository objects. Implementations only
/// accept customer objects (<c>Z*</c>/<c>Y*</c>) in local packages (<c>$*</c>) and
/// never repeat a write after a failure.
/// </summary>
public interface IAbapRepositoryWriter
{
    /// <summary>Read-only syntax check of stored or candidate source.</summary>
    Task<SyntaxCheckResult> CheckSyntaxAsync(SyntaxCheckRequest request, CancellationToken cancellationToken = default);

    Task<RepositoryWriteResult> CreateProgramAsync(ProgramCreateRequest request, CancellationToken cancellationToken = default);
    Task<RepositoryWriteResult> UpdateSourceAsync(SourceUpdateRequest request, CancellationToken cancellationToken = default);
    Task<RepositoryWriteResult> CreateFunctionGroupAsync(FunctionGroupCreateRequest request, CancellationToken cancellationToken = default);
    Task<RepositoryWriteResult> PutFunctionModuleAsync(FunctionModuleDefinition definition, CancellationToken cancellationToken = default);

    /// <summary>
    /// Deletes an object. <paramref name="objectType"/> is program, include,
    /// function_module, function_group, domain, data_element, table, structure, or table_type.
    /// </summary>
    Task<RepositoryWriteResult> DeleteObjectAsync(string objectType, string name, CancellationToken cancellationToken = default);

    Task<RepositoryWriteResult> PutDomainAsync(DomainDefinition definition, CancellationToken cancellationToken = default);
    Task<RepositoryWriteResult> PutDataElementAsync(DataElementDefinition definition, CancellationToken cancellationToken = default);
    Task<RepositoryWriteResult> PutStructureAsync(StructureDefinition definition, CancellationToken cancellationToken = default);
    /// <summary>
    /// Creates a transparent table, or appends non-key fields to an existing one.
    /// Any other change to an existing table is refused.
    /// </summary>
    Task<RepositoryWriteResult> PutTableAsync(TableDefinition definition, CancellationToken cancellationToken = default);

    Task<RepositoryWriteResult> PutTableTypeAsync(TableTypeDefinition definition, CancellationToken cancellationToken = default);
}
