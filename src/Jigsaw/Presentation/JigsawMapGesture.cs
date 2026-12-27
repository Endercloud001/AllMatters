using Godot;
using MegaCrit.Sts2.Core.Models;

namespace AllMatters.Jigsaw.Presentation;

/// <summary>Distinguishes exploration short-click selection from four-direction drag panning.</summary>
internal sealed class JigsawMapGesture
{
    internal const float DragThreshold = 8f;
    private const string GraveyardActTypeName = "Graveyard.Core.Acts.Graveyard";
    private const string ShameActTypeName = "TheShame.Core.ShameAct";

    internal static bool IsSupportedAct(ActModel? act) =>
        act != null && IsSupportedActType(act.GetType());

    internal static bool IsSupportedActType(Type? actType) =>
        JigsawCompatibility.MapModsEnabled && actType != null &&
        typeof(ActModel).IsAssignableFrom(actType) &&
        actType.FullName is GraveyardActTypeName or ShameActTypeName;

    private enum State
    {
        Idle,
        Pending,
        Panning
    }

    private State state;
    private Vector2 pressPosition;
    private Vector2 lastPosition;
    private int? pressedNodeId;

    internal bool IsActive => state != State.Idle;
    internal bool IsPanning => state == State.Panning;

    internal void Reset()
    {
        state = State.Idle;
        pressedNodeId = null;
    }

    internal void BeginPress(Vector2 canvasPosition, int? nodeId)
    {
        state = State.Pending;
        pressPosition = canvasPosition;
        lastPosition = canvasPosition;
        pressedNodeId = nodeId;
    }

    internal bool UpdateMotion(Vector2 canvasPosition, out Vector2 panDelta)
    {
        if (state == State.Idle)
        {
            panDelta = Vector2.Zero;
            return false;
        }

        if (state == State.Pending)
        {
            var total = canvasPosition - pressPosition;
            if (total.LengthSquared() <= DragThreshold * DragThreshold)
            {
                panDelta = Vector2.Zero;
                return false;
            }

            state = State.Panning;
            pressedNodeId = null;
            lastPosition = canvasPosition;
            panDelta = total;
            return true;
        }

        panDelta = canvasPosition - lastPosition;
        lastPosition = canvasPosition;
        return true;
    }

    internal bool EndRelease(Vector2 canvasPosition, bool canActivateAtRelease, int? releaseNodeId, out int? activateNodeId)
    {
        activateNodeId = null;
        if (state == State.Idle)
        {
            return false;
        }

        bool wasPending = state == State.Pending;
        int? candidate = pressedNodeId;
        Reset();
        if (wasPending && canActivateAtRelease && candidate != null && releaseNodeId == candidate &&
            (canvasPosition - pressPosition).LengthSquared() <= DragThreshold * DragThreshold)
        {
            activateNodeId = candidate;
        }

        return true;
    }
}
