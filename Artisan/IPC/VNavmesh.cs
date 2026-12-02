using ECommons.EzIpcManager;
using ECommons.Reflection;
using System;
using System.Collections.Generic;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;

#pragma warning disable CS0649 // the delegates below are assigned by EzIPC.Init
#pragma warning disable CS8618

namespace Artisan.IPC
{
    /// <summary>
    ///     Calls into vnavmesh (https://github.com/awgil/ffxiv_navmesh), which builds navigation meshes for
    ///     zones and can pathfind and walk or fly the player along the result. EzIPC fills in each delegate
    ///     below with the matching "vnavmesh.*" call. They are wrapped so that a call made while vnavmesh is
    ///     missing or not ready returns the default value (false, 0, null) instead of throwing.
    /// </summary>
    internal static class VNavmesh
    {
        internal static void Init() => EzIPC.Init(typeof(VNavmesh), "vnavmesh", SafeWrapper.AnyException);

        internal static bool IsEnabled() => DalamudReflector.TryGetDalamudPlugin("vnavmesh", out _, false, true);

        /// <summary>Whether the player is on their way somewhere: either still pathfinding or already moving.</summary>
        internal static bool IsBusy() => IsEnabled() && (SimpleMoveInProgress() || PathfindInProgress() || IsRunning());

        // ---------------------------------------------------------------- Nav: the mesh for the current zone

        /// <summary>Whether a mesh is loaded for the current zone. Nothing below works until it is.</summary>
        [EzIPC("Nav.IsReady")] internal static Func<bool> IsReady;

        /// <summary>Progress of the mesh being built or loaded, 0 to 1; negative when nothing is in progress.</summary>
        [EzIPC("Nav.BuildProgress")] internal static Func<float> BuildProgress;

        /// <summary>Reloads the current zone's mesh, from the cache if there is one.</summary>
        [EzIPC("Nav.Reload")] internal static Func<bool> Reload;

        /// <summary>Rebuilds the current zone's mesh from scratch.</summary>
        [EzIPC("Nav.Rebuild")] internal static Func<bool> Rebuild;

        /// <summary>Finds a path without moving: (from, to, fly). The task yields the waypoints.</summary>
        [EzIPC("Nav.Pathfind")] internal static Func<Vector3, Vector3, bool, Task<List<Vector3>>> Pathfind;

        /// <summary>As <see cref="Pathfind"/>, but ending anywhere within a range of the destination will do: (from, to, fly, range).</summary>
        [EzIPC("Nav.PathfindWithTolerance")] internal static Func<Vector3, Vector3, bool, float, Task<List<Vector3>>> PathfindWithTolerance;

        /// <summary>As <see cref="Pathfind"/>, keeping out of a circle: (from, to, fly, avoidCenter, avoidRadius).</summary>
        [EzIPC("Nav.PathfindAvoid")] internal static Func<Vector3, Vector3, bool, Vector3, float, Task<List<Vector3>>> PathfindAvoid;

        /// <summary>As <see cref="Pathfind"/>, abandoned when the token is cancelled: (from, to, fly, cancel).</summary>
        [EzIPC("Nav.PathfindCancelable")] internal static Func<Vector3, Vector3, bool, CancellationToken, Task<List<Vector3>>> PathfindCancelable;

        /// <summary>Drops every queued pathfind. vnavmesh does this by reloading the mesh.</summary>
        [EzIPC("Nav.PathfindCancelAll")] internal static Action PathfindCancelAll;

        [EzIPC("Nav.PathfindInProgress")] internal static Func<bool> PathfindInProgress;

        [EzIPC("Nav.PathfindNumQueued")] internal static Func<int> PathfindNumQueued;

        /// <summary>Whether vnavmesh loads a zone's mesh by itself on entering the zone.</summary>
        [EzIPC("Nav.IsAutoLoad")] internal static Func<bool> IsAutoLoad;

        [EzIPC("Nav.SetAutoLoad")] internal static Action<bool> SetAutoLoad;

        // ---------------------------------------------------------------- Query: points on the mesh

        /// <summary>The closest point on the mesh within a box around a point, if any: (point, halfExtentXZ, halfExtentY).</summary>
        [EzIPC("Query.Mesh.NearestPoint")] internal static Func<Vector3, float, float, Vector3?> NearestPoint;

        /// <summary>As <see cref="NearestPoint"/>, ignoring parts of the mesh that can't be reached.</summary>
        [EzIPC("Query.Mesh.NearestPointReachable")] internal static Func<Vector3, float, float, Vector3?> NearestPointReachable;

        /// <summary>(point, halfExtentY, allowUnreachable)</summary>
        [EzIPC("Query.Mesh.IsPointOnMesh")] internal static Func<Vector3, float, bool, bool> IsPointOnMesh;

        /// <summary>The floor beneath a point, somewhere to land after flying: (point, allowUnlandable, halfExtentXZ).</summary>
        [EzIPC("Query.Mesh.PointOnFloor")] internal static Func<Vector3, bool, float, Vector3?> PointOnFloor;

        /// <summary>The world position of the flag on the player's map, if one is set in this zone.</summary>
        [EzIPC("Query.Mesh.FlagToPoint")] internal static Func<Vector3?> FlagToPoint;

        // ---------------------------------------------------------------- Path: following waypoints

        /// <summary>Moves the player along waypoints that have already been worked out: (waypoints, fly).</summary>
        [EzIPC("Path.MoveTo")] internal static Action<List<Vector3>, bool> MoveTo;

        /// <summary>Stops moving and forgets the path.</summary>
        [EzIPC("Path.Stop")] internal static Action Stop;

        /// <summary>Whether the player is currently being moved along a path.</summary>
        [EzIPC("Path.IsRunning")] internal static Func<bool> IsRunning;

        [EzIPC("Path.NumWaypoints")] internal static Func<int> NumWaypoints;

        [EzIPC("Path.ListWaypoints")] internal static Func<List<Vector3>> ListWaypoints;

        /// <summary>Whether vnavmesh may move the player. Turning it off pauses a path without dropping it.</summary>
        [EzIPC("Path.GetMovementAllowed")] internal static Func<bool> GetMovementAllowed;

        [EzIPC("Path.SetMovementAllowed")] internal static Action<bool> SetMovementAllowed;

        [EzIPC("Path.GetAlignCamera")] internal static Func<bool> GetAlignCamera;

        [EzIPC("Path.SetAlignCamera")] internal static Action<bool> SetAlignCamera;

        /// <summary>How close to a waypoint counts as having reached it.</summary>
        [EzIPC("Path.GetTolerance")] internal static Func<float> GetTolerance;

        [EzIPC("Path.SetTolerance")] internal static Action<float> SetTolerance;

        // ---------------------------------------------------------------- SimpleMove: pathfind and go

        /// <summary>Finds a path from the player to a destination and starts along it: (destination, fly). False if it couldn't start.</summary>
        [EzIPC("SimpleMove.PathfindAndMoveTo")] internal static Func<Vector3, bool, bool> PathfindAndMoveTo;

        /// <summary>As <see cref="PathfindAndMoveTo"/>, stopping once within a range of the destination: (destination, fly, range).</summary>
        [EzIPC("SimpleMove.PathfindAndMoveCloseTo")] internal static Func<Vector3, bool, float, bool> PathfindAndMoveCloseTo;

        /// <summary>Whether a <see cref="PathfindAndMoveTo"/> request is still working out its path.</summary>
        [EzIPC("SimpleMove.PathfindInProgress")] internal static Func<bool> SimpleMoveInProgress;

        // ---------------------------------------------------------------- vnavmesh's own UI

        [EzIPC("Window.IsOpen")] internal static Func<bool> IsWindowOpen;

        [EzIPC("Window.SetOpen")] internal static Action<bool> SetWindowOpen;

        [EzIPC("DTR.IsShown")] internal static Func<bool> IsDtrShown;

        [EzIPC("DTR.SetShown")] internal static Action<bool> SetDtrShown;
    }
}
