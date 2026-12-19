using System;
using Godot;

namespace MikeSurvival.Godot;

/// <summary>Articulated 3D survivor figure driven by walked distance,
/// pack/can load, and resting/sleeping posture.</summary>
public partial class Survivor3D : Node3D
{
    private const float WalkCycleMeters = 1.4f;
    private const float MinWalkSpeedMps = 0.05f;

    private Node3D _bodyPivot = null!;
    private Node3D _leftLegPivot = null!;
    private Node3D _rightLegPivot = null!;
    private Node3D _leftArmPivot = null!;
    private Node3D _rightArmPivot = null!;
    private MeshInstance3D _packMesh = null!;
    private MeshInstance3D _canMesh = null!;

    private float _walkPhase;
    private float _swingAmount;

    public override void _Ready()
    {
        var coatMat = MakeMat(new Color(0.24f, 0.34f, 0.27f));
        var pantsMat = MakeMat(new Color(0.24f, 0.25f, 0.28f));
        var bootMat = MakeMat(new Color(0.18f, 0.14f, 0.11f));
        var skinMat = MakeMat(new Color(0.76f, 0.62f, 0.50f));
        var hairMat = MakeMat(new Color(0.18f, 0.15f, 0.12f));
        var packMat = MakeMat(new Color(0.46f, 0.32f, 0.18f));
        var canMat = MakeMat(new Color(0.20f, 0.48f, 0.70f));

        _bodyPivot = new Node3D();
        AddChild(_bodyPivot);

        // Torso (centered around Y = 1.14 m)
        _bodyPivot.AddChild(new MeshInstance3D
        {
            Mesh = new BoxMesh { Size = new Vector3(0.42f, 0.56f, 0.24f) },
            MaterialOverride = coatMat,
            Position = new Vector3(0.0f, 1.14f, 0.0f),
        });

        // Head + cap/hair block
        _bodyPivot.AddChild(new MeshInstance3D
        {
            Mesh = new SphereMesh { Radius = 0.14f, Height = 0.28f },
            MaterialOverride = skinMat,
            Position = new Vector3(0.0f, 1.58f, 0.0f),
        });

        _bodyPivot.AddChild(new MeshInstance3D
        {
            Mesh = new SphereMesh { Radius = 0.145f, Height = 0.18f },
            MaterialOverride = hairMat,
            Position = new Vector3(0.0f, 1.64f, 0.01f),
        });

        // Backpack on the back (+Z is behind the survivor since forward is -Z)
        _packMesh = new MeshInstance3D
        {
            Mesh = new BoxMesh { Size = new Vector3(0.36f, 0.48f, 0.22f) },
            MaterialOverride = packMat,
            Position = new Vector3(0.0f, 1.16f, 0.22f),
            Visible = false,
        };
        _bodyPivot.AddChild(_packMesh);

        // Legs (pivoted at hip height 0.86 m)
        _leftLegPivot = MakeLimbPivot(new Vector3(-0.12f, 0.86f, 0.0f),
            new Vector3(0.14f, 0.72f, 0.16f), pantsMat, bootMat, isLeg: true);
        _rightLegPivot = MakeLimbPivot(new Vector3(0.12f, 0.86f, 0.0f),
            new Vector3(0.14f, 0.72f, 0.16f), pantsMat, bootMat, isLeg: true);
        _bodyPivot.AddChild(_leftLegPivot);
        _bodyPivot.AddChild(_rightLegPivot);

        // Arms (pivoted at shoulder height 1.38 m)
        _leftArmPivot = MakeLimbPivot(new Vector3(-0.29f, 1.38f, 0.0f),
            new Vector3(0.11f, 0.56f, 0.11f), coatMat, skinMat, isLeg: false);
        _rightArmPivot = MakeLimbPivot(new Vector3(0.29f, 1.38f, 0.0f),
            new Vector3(0.11f, 0.56f, 0.11f), coatMat, skinMat, isLeg: false);
        _bodyPivot.AddChild(_leftArmPivot);
        _bodyPivot.AddChild(_rightArmPivot);

        // 20 kg water jerrycan hanging from right hand
        _canMesh = new MeshInstance3D
        {
            Mesh = new BoxMesh { Size = new Vector3(0.18f, 0.34f, 0.28f) },
            MaterialOverride = canMat,
            Position = new Vector3(0.06f, -0.68f, -0.02f),
            Visible = false,
        };
        _rightArmPivot.AddChild(_canMesh);
    }

    public void UpdatePose(float movedMeters, bool moving, double packKg,
        bool carrying, bool sleeping, bool resting, float deltaSeconds)
    {
        float speedMps = deltaSeconds > 1e-4f ? (movedMeters / deltaSeconds) : 0.0f;
        if (moving && speedMps > MinWalkSpeedMps)
        {
            _walkPhase = (_walkPhase + movedMeters * (MathF.Tau / WalkCycleMeters)) % MathF.Tau;
            _swingAmount = Mathf.MoveToward(_swingAmount, 1.0f, deltaSeconds * 6.0f);
        }
        else
        {
            _swingAmount = Mathf.MoveToward(_swingAmount, 0.0f, deltaSeconds * 6.0f);
        }

        // Remove pack from back while lying supine so it does not clip underground.
        _packMesh.Visible = packKg > 0.5 && !sleeping;
        if (_packMesh.Visible)
        {
            float scale = Mathf.Clamp(0.65f + (float)(packKg / 25.0) * 0.55f, 0.65f, 1.2f);
            _packMesh.Scale = new Vector3(1.0f, scale, scale);
        }
        _canMesh.Visible = carrying && !sleeping;

        if (sleeping)
        {
            _bodyPivot.Position = new Vector3(0.0f, 0.22f, 0.0f);
            _bodyPivot.Rotation = new Vector3(Mathf.DegToRad(88.0f), 0.0f, 0.0f);
            _leftLegPivot.Rotation = Vector3.Zero;
            _rightLegPivot.Rotation = Vector3.Zero;
            _leftArmPivot.Rotation = Vector3.Zero;
            _rightArmPivot.Rotation = Vector3.Zero;
            return;
        }

        if (resting)
        {
            // Seated/hunched rest posture: lower hips while angling legs forward so boots stay at ground level (Y >= 0).
            _bodyPivot.Position = new Vector3(0.0f, -0.26f, 0.0f);
            _bodyPivot.Rotation = new Vector3(Mathf.DegToRad(-12.0f), 0.0f, 0.0f);
            float seatedLegPitch = Mathf.DegToRad(58.0f);
            _leftLegPivot.Rotation = new Vector3(seatedLegPitch, 0.0f, 0.0f);
            _rightLegPivot.Rotation = new Vector3(seatedLegPitch, 0.0f, 0.0f);
            _leftArmPivot.Rotation = new Vector3(Mathf.DegToRad(20.0f), 0.0f, 0.0f);
            _rightArmPivot.Rotation = new Vector3(Mathf.DegToRad(20.0f), 0.0f, carrying ? 0.10f : 0.0f);
            return;
        }

        float bob = MathF.Abs(MathF.Sin(_walkPhase)) * 0.045f * _swingAmount;
        _bodyPivot.Position = new Vector3(0.0f, bob, 0.0f);
        _bodyPivot.Rotation = Vector3.Zero;

        float legSwing = MathF.Sin(_walkPhase) * 0.52f * _swingAmount;
        float armSwing = MathF.Sin(_walkPhase) * 0.38f * _swingAmount;
        _leftLegPivot.Rotation = new Vector3(legSwing, 0.0f, 0.0f);
        _rightLegPivot.Rotation = new Vector3(-legSwing, 0.0f, 0.0f);
        _leftArmPivot.Rotation = new Vector3(-armSwing, 0.0f, 0.0f);
        // Positive Z rotation swings the right arm (+X shoulder) outward away from the thigh so the water can clears the leg.
        _rightArmPivot.Rotation = new Vector3(carrying ? 0.06f : armSwing, 0.0f, carrying ? 0.10f : 0.0f);
    }

    private static Node3D MakeLimbPivot(Vector3 pivotPos, Vector3 size,
        StandardMaterial3D limbMat, StandardMaterial3D tipMat, bool isLeg)
    {
        var pivot = new Node3D { Position = pivotPos };
        pivot.AddChild(new MeshInstance3D
        {
            Mesh = new BoxMesh { Size = size },
            MaterialOverride = limbMat,
            Position = new Vector3(0.0f, -size.Y * 0.5f, 0.0f),
        });

        pivot.AddChild(new MeshInstance3D
        {
            Mesh = new BoxMesh
            {
                Size = isLeg
                    ? new Vector3(size.X * 1.05f, 0.14f, size.Z * 1.45f)
                    : new Vector3(size.X * 0.95f, 0.11f, size.Z * 0.95f),
            },
            MaterialOverride = tipMat,
            Position = isLeg
                ? new Vector3(0.0f, -size.Y - 0.07f, -0.04f)
                : new Vector3(0.0f, -size.Y - 0.05f, 0.0f),
        });
        return pivot;
    }

    private static StandardMaterial3D MakeMat(Color color) => new()
    {
        AlbedoColor = color,
        Roughness = 0.88f,
        Metallic = 0.0f,
    };
}
