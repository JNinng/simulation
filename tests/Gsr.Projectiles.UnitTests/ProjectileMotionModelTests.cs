using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Random;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Domains.Projectiles.Contracts;
using Gsr.Domains.Projectiles.Runtime;
using Gsr.Spatial.Contracts;
using Xunit;

namespace Gsr.Projectiles.UnitTests;

public sealed class ProjectileMotionModelTests
{
    [Fact]
    public void LinearMotionModel_ConstantVelocity_IntegratesExactPositionVelocityAgeAndLifetime()
    {
        ProjectileTestHarness harness = new();
        ProjectileDefinition definition = ProjectileTestData.Definition(lifetimeUnits: 100);
        harness.Register(definition);
        StableId projectileId = harness.SpawnOk(
            definition.Definition,
            ProjectileTestData.Anchor(1, 2, 3),
            new SpatialCoordinate(3, 4, -1));

        Result<BatchUpdateResult> tick1 = harness.Processor.ProcessTick(
            new ProjectileTickInput(1, ProjectileTestData.Domain, 1));
        Assert.True(tick1.IsSuccess);
        ProjectileState after1 = harness.GetOk(projectileId);
        Assert.Equal(new SpatialCoordinate(4, 6, 2), after1.Position.Coordinate);
        Assert.Equal(new SpatialCoordinate(3, 4, -1), after1.Velocity);
        Assert.Equal(1, after1.AgeUnits);
        Assert.Equal(99, after1.RemainingLifetimeUnits);
        Assert.Empty(tick1.Value.Intents);
        Assert.Empty(tick1.Value.Events);
        Assert.Empty(tick1.Value.RetiredProjectileIds);
        Assert.Empty(tick1.Value.Errors);
        Assert.Equal(1, tick1.Value.ProcessedCount);

        Result<BatchUpdateResult> tick2 = harness.Processor.ProcessTick(
            new ProjectileTickInput(2, ProjectileTestData.Domain, 2));
        Assert.True(tick2.IsSuccess);
        ProjectileState after2 = harness.GetOk(projectileId);
        Assert.Equal(new SpatialCoordinate(7, 10, 1), after2.Position.Coordinate);
        Assert.Equal(2, after2.AgeUnits);
        Assert.Equal(98, after2.RemainingLifetimeUnits);
    }

    [Fact]
    public void LinearMotionModel_ZeroVelocity_KeepsPositionAndStillAges()
    {
        ProjectileTestHarness harness = new();
        ProjectileDefinition definition = ProjectileTestData.Definition();
        harness.Register(definition);
        StableId projectileId = harness.SpawnOk(
            definition.Definition,
            ProjectileTestData.Anchor(5, 6, 7),
            new SpatialCoordinate(0, 0, 0));

        Result<BatchUpdateResult> tick = harness.Processor.ProcessTick(
            new ProjectileTickInput(1, ProjectileTestData.Domain, 1));

        Assert.True(tick.IsSuccess);
        ProjectileState state = harness.GetOk(projectileId);
        Assert.Equal(new SpatialCoordinate(5, 6, 7), state.Position.Coordinate);
        Assert.Equal(1, state.AgeUnits);
        Assert.Equal(99, state.RemainingLifetimeUnits);
    }

    [Fact]
    public void LinearMotionModel_CoordinateOverflow_RecordsBudgetExceededAndKeepsState()
    {
        ProjectileTestHarness harness = new();
        ProjectileDefinition definition = ProjectileTestData.Definition();
        harness.Register(definition);
        StableId projectileId = harness.SpawnOk(
            definition.Definition,
            ProjectileTestData.Anchor(long.MaxValue - 1, 0, 0),
            new SpatialCoordinate(10, 0, 0));

        Result<BatchUpdateResult> tick = harness.Processor.ProcessTick(
            new ProjectileTickInput(1, ProjectileTestData.Domain, 1));

        Assert.True(tick.IsSuccess);
        ProjectileBatchError error = Assert.Single(tick.Value.Errors);
        Assert.Equal(projectileId, error.ProjectileId);
        Assert.Equal(ErrorCode.BudgetExceeded, error.Error.Code);
        Assert.Empty(tick.Value.Events);
        ProjectileState state = harness.GetOk(projectileId);
        Assert.Equal(new SpatialCoordinate(long.MaxValue - 1, 0, 0), state.Position.Coordinate);
        Assert.Equal(0, state.AgeUnits);
    }

    [Fact]
    public void LinearMotionModel_NegativeDelta_ReturnsValidationFailed()
    {
        ProjectileDefinition definition = ProjectileTestData.Definition();
        IMotionModel model = new LinearMotionModel();
        ProjectileMotionStepContext context = CreateContext(
            definition,
            ProjectileTestData.Anchor(0),
            new SpatialCoordinate(1, 0, 0),
            deltaUnits: -1);

        Result<ProjectileMotionStep> result = model.Step(context);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void ParabolicMotionModel_Gravity_IntegratesVelocityAndPositionExactly()
    {
        ProjectileTestHarness harness = new();
        ProjectileDefinition definition = ProjectileTestData.Definition(
            motionModel: ProjectileMotionModelKinds.Parabolic,
            parabolic: new ParabolicMotionParameters(new SpatialCoordinate(0, 0, -1)));
        harness.Register(definition);
        StableId projectileId = harness.SpawnOk(
            definition.Definition,
            ProjectileTestData.Anchor(0, 0, 0),
            new SpatialCoordinate(10, 0, 10));

        Result<BatchUpdateResult> tick = harness.Processor.ProcessTick(
            new ProjectileTickInput(1, ProjectileTestData.Domain, 1));

        Assert.True(tick.IsSuccess);
        ProjectileState state = harness.GetOk(projectileId);
        Assert.Equal(new SpatialCoordinate(10, 0, 9), state.Position.Coordinate);
        Assert.Equal(new SpatialCoordinate(10, 0, 9), state.Velocity);
        Assert.Equal(1, state.AgeUnits);
    }

    [Fact]
    public void ParabolicMotionModel_TwoUnitStep_MatchesTwoSingleUnitSteps()
    {
        ProjectileDefinition definition = ProjectileTestData.Definition(
            motionModel: ProjectileMotionModelKinds.Parabolic,
            parabolic: new ParabolicMotionParameters(new SpatialCoordinate(0, 0, -2)));
        ProjectileTestHarness splitHarness = new();
        ProjectileTestHarness wholeHarness = new();
        splitHarness.Register(definition);
        wholeHarness.Register(definition);
        StableId splitId = splitHarness.SpawnOk(
            definition.Definition,
            ProjectileTestData.Anchor(0, 0, 10),
            new SpatialCoordinate(5, 0, 10));
        StableId wholeId = wholeHarness.SpawnOk(
            definition.Definition,
            ProjectileTestData.Anchor(0, 0, 10),
            new SpatialCoordinate(5, 0, 10));

        Assert.True(splitHarness.Processor.ProcessTick(ProjectileTestData.Domain, 1, 1).IsSuccess);
        Assert.True(splitHarness.Processor.ProcessTick(ProjectileTestData.Domain, 2, 2).IsSuccess);
        Assert.True(wholeHarness.Processor.ProcessTick(ProjectileTestData.Domain, 2, 2).IsSuccess);

        ProjectileState split = splitHarness.GetOk(splitId);
        ProjectileState whole = wholeHarness.GetOk(wholeId);
        Assert.Equal(whole.Position, split.Position);
        Assert.Equal(whole.Velocity, split.Velocity);
        Assert.Equal(whole.AgeUnits, split.AgeUnits);
        Assert.Equal(whole.RemainingLifetimeUnits, split.RemainingLifetimeUnits);
    }

    [Fact]
    public void ParabolicMotionModel_VelocityOverflow_RecordsBudgetExceededAndKeepsState()
    {
        ProjectileTestHarness harness = new();
        ProjectileDefinition definition = ProjectileTestData.Definition(
            motionModel: ProjectileMotionModelKinds.Parabolic,
            parabolic: new ParabolicMotionParameters(new SpatialCoordinate(0, 0, 1)));
        harness.Register(definition);
        StableId projectileId = harness.SpawnOk(
            definition.Definition,
            ProjectileTestData.Anchor(0, 0, 0),
            new SpatialCoordinate(0, 0, long.MaxValue));

        Result<BatchUpdateResult> tick = harness.Processor.ProcessTick(ProjectileTestData.Domain, 1, 1);

        Assert.True(tick.IsSuccess);
        Assert.Single(tick.Value.Errors);
        Assert.Equal(ErrorCode.BudgetExceeded, tick.Value.Errors[0].Error.Code);
        ProjectileState state = harness.GetOk(projectileId);
        Assert.Equal(new SpatialCoordinate(0, 0, 0), state.Position.Coordinate);
        Assert.Equal(new SpatialCoordinate(0, 0, long.MaxValue), state.Velocity);
    }

    [Fact]
    public void HomingMotionModel_TurnLimit_SteersVelocityWithinBudgetAndMoves()
    {
        ProjectileTestHarness harness = new();
        ProjectileDefinition definition = ProjectileTestData.Definition(
            motionModel: ProjectileMotionModelKinds.Homing,
            homing: new HomingMotionParameters(MaxTurnPerUnitQuantized: 2));
        harness.Register(definition);
        ObjectRef target = ProjectileTestData.Target(50);
        harness.Spatial.SetAnchor(target, new SpatialAnchor(
            ProjectileTestData.Frame3D.Id,
            new SpatialCoordinate(0, 100, 0)));
        StableId projectileId = harness.SpawnOk(
            definition.Definition,
            ProjectileTestData.Anchor(0),
            new SpatialCoordinate(10, 0, 0),
            target: target);

        Result<BatchUpdateResult> tick = harness.Processor.ProcessTick(ProjectileTestData.Domain, 1, 1);

        Assert.True(tick.IsSuccess);
        Assert.Empty(tick.Value.Errors);
        ProjectileState state = harness.GetOk(projectileId);
        Assert.Equal(new SpatialCoordinate(8, 2, 0), state.Velocity);
        Assert.Equal(new SpatialCoordinate(8, 2, 0), state.Position.Coordinate);
    }

    [Fact]
    public void HomingMotionModel_NoTarget_DriftsWithCurrentVelocityAndNoDraws()
    {
        ProjectileTestHarness harness = new();
        ProjectileDefinition definition = ProjectileTestData.Definition(
            motionModel: ProjectileMotionModelKinds.Homing,
            homing: new HomingMotionParameters(MaxTurnPerUnitQuantized: 5, ScatterAmplitudeQuantized: 9));
        harness.Register(definition);
        StableId projectileId = harness.SpawnOk(
            definition.Definition,
            ProjectileTestData.Anchor(0),
            new SpatialCoordinate(3, 4, 0));

        Result<BatchUpdateResult> tick = harness.Processor.ProcessTick(ProjectileTestData.Domain, 1, 1);

        Assert.True(tick.IsSuccess);
        ProjectileState state = harness.GetOk(projectileId);
        Assert.Equal(new SpatialCoordinate(3, 4, 0), state.Position.Coordinate);
        Assert.Equal(new SpatialCoordinate(3, 4, 0), state.Velocity);
        Assert.Equal(0UL, state.RngState.DrawCount);
    }

    [Fact]
    public void HomingMotionModel_TargetMissingContinue_ClearsTargetAndDrifts()
    {
        ProjectileTestHarness harness = new();
        ProjectileDefinition definition = ProjectileTestData.Definition(
            motionModel: ProjectileMotionModelKinds.Homing,
            homing: new HomingMotionParameters(
                MaxTurnPerUnitQuantized: 5,
                HoldTargetReferenceOnLoss: false),
            targetLostPolicy: ProjectileTargetLostPolicy.Continue);
        harness.Register(definition);
        ObjectRef target = ProjectileTestData.Target(51);
        harness.Resolver.MarkMissing(target);
        StableId projectileId = harness.SpawnOk(
            definition.Definition,
            ProjectileTestData.Anchor(0),
            new SpatialCoordinate(3, 4, 0),
            target: target);

        Result<BatchUpdateResult> tick = harness.Processor.ProcessTick(ProjectileTestData.Domain, 1, 1);

        Assert.True(tick.IsSuccess);
        ProjectileState state = harness.GetOk(projectileId);
        Assert.Null(state.Target);
        Assert.Equal(new SpatialCoordinate(3, 4, 0), state.Position.Coordinate);
        Assert.Empty(tick.Value.RetiredProjectileIds);
    }

    [Fact]
    public void HomingMotionModel_TargetMissingContinueWithHold_KeepsTargetReferenceAndDrifts()
    {
        ProjectileTestHarness harness = new();
        ProjectileDefinition definition = ProjectileTestData.Definition(
            motionModel: ProjectileMotionModelKinds.Homing,
            homing: new HomingMotionParameters(
                MaxTurnPerUnitQuantized: 5,
                HoldTargetReferenceOnLoss: true),
            targetLostPolicy: ProjectileTargetLostPolicy.Continue);
        harness.Register(definition);
        ObjectRef target = ProjectileTestData.Target(52);
        harness.Resolver.MarkMissing(target);
        StableId projectileId = harness.SpawnOk(
            definition.Definition,
            ProjectileTestData.Anchor(0),
            new SpatialCoordinate(3, 4, 0),
            target: target);

        Result<BatchUpdateResult> tick = harness.Processor.ProcessTick(ProjectileTestData.Domain, 1, 1);

        Assert.True(tick.IsSuccess);
        ProjectileState state = harness.GetOk(projectileId);
        Assert.Equal(target, state.Target);
        Assert.Equal(new SpatialCoordinate(3, 4, 0), state.Position.Coordinate);
    }

    [Fact]
    public void HomingMotionModel_TargetAnchorFrameMismatch_RecordsValidationFailedAndKeepsState()
    {
        ProjectileTestHarness harness = new();
        ProjectileDefinition definition = ProjectileTestData.Definition(
            motionModel: ProjectileMotionModelKinds.Homing,
            homing: new HomingMotionParameters(MaxTurnPerUnitQuantized: 5));
        harness.Register(definition);
        ObjectRef target = ProjectileTestData.Target(53);
        harness.Spatial.SetAnchor(target, new SpatialAnchor(
            ProjectileTestData.Frame2D.Id,
            new SpatialCoordinate(0, 100, 0)));
        StableId projectileId = harness.SpawnOk(
            definition.Definition,
            ProjectileTestData.Anchor(0, frame: ProjectileTestData.Frame3D),
            new SpatialCoordinate(10, 0, 0),
            target: target);

        Result<BatchUpdateResult> tick = harness.Processor.ProcessTick(ProjectileTestData.Domain, 1, 1);

        Assert.True(tick.IsSuccess);
        Assert.Single(tick.Value.Errors);
        Assert.Equal(ErrorCode.ValidationFailed, tick.Value.Errors[0].Error.Code);
        ProjectileState state = harness.GetOk(projectileId);
        Assert.Equal(new SpatialCoordinate(10, 0, 0), state.Velocity);
        Assert.Equal(new SpatialCoordinate(0, 0, 0), state.Position.Coordinate);
    }

    [Fact]
    public void HomingMotionModel_ScatterWithoutRandomStream_ReturnsInvalidState()
    {
        ProjectileDefinition definition = ProjectileTestData.Definition(
            motionModel: ProjectileMotionModelKinds.Homing,
            homing: new HomingMotionParameters(
                MaxTurnPerUnitQuantized: 5,
                ScatterAmplitudeQuantized: 3));
        IMotionModel model = new HomingMotionModel();
        SpatialAnchor targetAnchor = new(
            ProjectileTestData.Frame3D.Id,
            new SpatialCoordinate(0, 100, 0));
        ProjectileMotionStepContext context = CreateContext(
            definition,
            ProjectileTestData.Anchor(0),
            new SpatialCoordinate(10, 0, 0),
            deltaUnits: 1,
            targetAnchor: targetAnchor);

        Result<ProjectileMotionStep> result = model.Step(context);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidState, result.Error.Code);
    }

    [Fact]
    public void HomingMotionModel_2DFrame_KeepsZeroZVelocityAndPosition()
    {
        ProjectileTestHarness harness = new();
        ProjectileDefinition definition = ProjectileTestData.Definition(
            motionModel: ProjectileMotionModelKinds.Homing,
            frame: ProjectileTestData.Frame2D,
            homing: new HomingMotionParameters(
                MaxTurnPerUnitQuantized: 5,
                ScatterAmplitudeQuantized: 2));
        harness.Register(definition);
        ObjectRef target = ProjectileTestData.Target(54);
        harness.Spatial.SetAnchor(target, new SpatialAnchor(
            ProjectileTestData.Frame2D.Id,
            new SpatialCoordinate(0, 100, 0)));
        StableId projectileId = harness.SpawnOk(
            definition.Definition,
            ProjectileTestData.Anchor(0, 0, 0, ProjectileTestData.Frame2D),
            new SpatialCoordinate(10, 0, 0),
            target: target);

        Result<BatchUpdateResult> tick = harness.Processor.ProcessTick(ProjectileTestData.Domain, 1, 1);

        Assert.True(tick.IsSuccess);
        ProjectileState state = harness.GetOk(projectileId);
        Assert.Equal(0, state.Position.Coordinate.Z);
        Assert.Equal(0, state.Velocity.Z);
    }

    [Fact]
    public void HomingMotionModel_DriftOverflow_RecordsBudgetExceededAndKeepsState()
    {
        ProjectileTestHarness harness = new();
        ProjectileDefinition definition = ProjectileTestData.Definition(
            motionModel: ProjectileMotionModelKinds.Homing,
            homing: new HomingMotionParameters(MaxTurnPerUnitQuantized: 5));
        harness.Register(definition);
        StableId projectileId = harness.SpawnOk(
            definition.Definition,
            ProjectileTestData.Anchor(long.MaxValue - 1, 0, 0),
            new SpatialCoordinate(10, 0, 0));

        Result<BatchUpdateResult> tick = harness.Processor.ProcessTick(
            ProjectileTestData.Domain,
            1,
            1);

        Assert.True(tick.IsSuccess);
        Assert.Single(tick.Value.Errors);
        Assert.Equal(ErrorCode.BudgetExceeded, tick.Value.Errors[0].Error.Code);
        ProjectileState state = harness.GetOk(projectileId);
        Assert.Equal(new SpatialCoordinate(long.MaxValue - 1, 0, 0), state.Position.Coordinate);
    }

    [Fact]
    public void CustomMotionModel_RegisteredAndValidated_UsedByProcessor()
    {
        MotionModelRegistry models = new(registerBuiltIns: false);
        ShiftMotionModel model = new();
        Assert.True(models.Register(model).IsSuccess);
        ProjectileTestHarness harness = new(models: models);
        ProjectileDefinition definition = ProjectileTestData.Definition(
            motionModel: model.Kind,
            customMotionParameterSchema: new SchemaId("test.motion.params"),
            customMotionParameterSchemaVersion: 1,
            customMotionParameters: new byte[] { 1 });
        harness.Register(definition);
        StableId projectileId = harness.SpawnOk(
            definition.Definition,
            ProjectileTestData.Anchor(0),
            new SpatialCoordinate(0, 0, 0));

        Result<BatchUpdateResult> tick = harness.Processor.ProcessTick(ProjectileTestData.Domain, 1, 3);

        Assert.True(tick.IsSuccess);
        ProjectileState state = harness.GetOk(projectileId);
        Assert.Equal(new SpatialCoordinate(3, 0, 0), state.Position.Coordinate);
    }

    [Fact]
    public void CustomMotionModel_WrongSchemaInValidate_RejectsDefinition()
    {
        MotionModelRegistry models = new(registerBuiltIns: false);
        ShiftMotionModel model = new();
        Assert.True(models.Register(model).IsSuccess);
        ProjectileDefinitionRegistry definitions = new(models);
        ProjectileDefinition definition = ProjectileTestData.Definition(
            motionModel: model.Kind,
            customMotionParameterSchema: new SchemaId("test.wrong-params"),
            customMotionParameterSchemaVersion: 1,
            customMotionParameters: new byte[] { 1 });

        Result<Unit> result = definitions.Register(definition);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    private static ProjectileMotionStepContext CreateContext(
        ProjectileDefinition definition,
        SpatialAnchor position,
        SpatialCoordinate velocity,
        long deltaUnits,
        SpatialAnchor? targetAnchor = null,
        IRandomStream? randomStream = null,
        long ageUnits = 0)
    {
        return new ProjectileMotionStepContext(
            definition,
            ProjectileTestData.Stable(1),
            ProjectileTestData.Owner(),
            null,
            position,
            velocity,
            ageUnits,
            deltaUnits,
            targetAnchor,
            randomStream);
    }

    private sealed class ShiftMotionModel : IMotionModel
    {
        public MotionModelKindId Kind { get; } = new("test.projectiles.motion.shift");

        public bool RequiresRandomStream => false;

        public bool RequiresTargetAnchor => false;

        public Result<Unit> Validate(ProjectileDefinition definition)
        {
            if (definition.MotionModel != Kind ||
                definition.CustomMotionParameterSchema != new SchemaId("test.motion.params") ||
                definition.CustomMotionParameterSchemaVersion != 1)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    "Shift motion requires test.motion.params v1."));
            }

            return Result<Unit>.Success(Unit.Value);
        }

        public Result<ProjectileMotionStep> Step(in ProjectileMotionStepContext context)
        {
            return Result<ProjectileMotionStep>.Success(new ProjectileMotionStep(
                new SpatialAnchor(
                    context.Position.Frame,
                    new SpatialCoordinate(
                        context.Position.Coordinate.X + context.DeltaUnits,
                        context.Position.Coordinate.Y,
                        context.Position.Coordinate.Z)),
                context.Velocity));
        }
    }
}
