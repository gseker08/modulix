using Modulix.Core.Authorization;
using Modulix.Core.Contracts.Authorization;

namespace Modulix.Core.Tests.Authorization;

public class RoleAssignLevelTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    public void Levels_one_to_seven_are_valid(int value)
    {
        var role = new Role("Satış", []);

        role.SetAssignLevel((RoleAssignLevel)value);

        Assert.Equal((RoleAssignLevel)value, role.AssignLevel);
        Assert.Equal((value & 1) != 0, role.AssignableToUser);
        Assert.Equal((value & 2) != 0, role.AssignableToUnit);
        Assert.Equal((value & 4) != 0, role.AssignableToTeam);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(8)]
    public void Levels_outside_the_range_are_rejected(int value)
    {
        var role = new Role("Satış", []);

        Assert.Throws<ArgumentException>(() => role.SetAssignLevel((RoleAssignLevel)value));
    }

    [Fact]
    public void Flag_values_do_not_change()
    {
        Assert.Equal(1, (int)RoleAssignLevel.User);
        Assert.Equal(2, (int)RoleAssignLevel.Unit);
        Assert.Equal(3, (int)RoleAssignLevel.Both);
        Assert.Equal(4, (int)RoleAssignLevel.Team);
    }

    [Fact]
    public void System_role_is_only_user_level()
    {
        var role = Role.CreateSystem();

        Assert.Equal(RoleAssignLevel.User, role.AssignLevel);
        Assert.Throws<RoleConflictException>(() => role.SetAssignLevel(RoleAssignLevel.Team));
    }
}
