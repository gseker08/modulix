using Modulix.Core.Authorization;
using Modulix.Core.Contracts.Authorization;

namespace Modulix.Core.Tests.Authorization;

/// <summary>İşlem başına kapsam hücresi: yalnızca güncelleme, silme ve atama hücre olur; okuma düzeyi rolün kapsamıdır.</summary>
public class RoleScopeOperationOverrideTests
{
    [Theory]
    [InlineData(RecordScopeOperation.Update)]
    [InlineData(RecordScopeOperation.Delete)]
    [InlineData(RecordScopeOperation.Assign)]
    public void Write_operations_are_accepted(RecordScopeOperation operation)
    {
        var cell = new RoleScopeOperationOverride(Guid.NewGuid(), "crm.company", operation, RecordScope.Own);

        Assert.Equal(operation, cell.Operation);
        Assert.Equal(RecordScope.Own, cell.Scope);
    }

    [Fact]
    public void Read_operation_is_rejected()
    {
        Assert.Throws<ArgumentException>(() =>
            new RoleScopeOperationOverride(Guid.NewGuid(), "crm.company", RecordScopeOperation.Read, RecordScope.Own));
    }

    [Fact]
    public void Undefined_operation_and_invalid_arguments_are_rejected()
    {
        Assert.Throws<ArgumentException>(() =>
            new RoleScopeOperationOverride(Guid.NewGuid(), "crm.company", (RecordScopeOperation)99, RecordScope.Own));
        Assert.Throws<ArgumentException>(() =>
            new RoleScopeOperationOverride(Guid.Empty, "crm.company", RecordScopeOperation.Update, RecordScope.Own));
        Assert.Throws<ArgumentException>(() =>
            new RoleScopeOperationOverride(Guid.NewGuid(), " ", RecordScopeOperation.Update, RecordScope.Own));
        Assert.Throws<ArgumentException>(() =>
            new RoleScopeOperationOverride(Guid.NewGuid(), "crm.company", RecordScopeOperation.Update, (RecordScope)99));
    }
}
