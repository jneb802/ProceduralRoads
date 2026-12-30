using System.Collections.Generic;
using UnityEngine;

namespace ProceduralRoads;

/// <summary>What stands about a survey stake's mast, each on the ground at its own place: its barrel, its crate and the pegs its guy ropes go to, which follow them.</summary>
internal sealed class StakeFeet : MonoBehaviour
{
    /// <summary>What would stand so far over or under the mast's foot, metres, is not shown: a drop or a wall is there.</summary>
    private const float Farthest = 1.5f;

    private readonly GroundedParts _parts = new();
    private readonly List<(Transform rope, Vector3 foot)?> _ropes = new();
    private int _version;
    private bool _stood;

    internal void Clear()
    {
        _parts.Clear();
        _ropes.Clear();
        _stood = false;
    }

    /// <summary>Adds <paramref name="shown"/> at <paramref name="off"/>; with a <paramref name="rope"/> that goes down from where it is itself to <paramref name="foot"/>, on it.</summary>
    internal void Add(Transform shown, Vector2 off, Transform? rope = null, Vector3 foot = default)
    {
        _parts.Add(shown, off);
        _ropes.Add(rope == null ? null : (rope, foot));
    }

    /// <summary>Stands them on the ground there is, where the stake has <paramref name="moved"/> or that may be another (<see cref="RouteGround.Version"/>).</summary>
    internal void Stand(bool moved)
    {
        if (_stood && !moved && _version == RouteGround.Version) return;
        (_stood, _version) = (true, RouteGround.Version);
        if (!_parts.Stand(transform, (x, z) => RouteGround.AimedStake(new Vector2(x, z)).y)) return;
        for (int i = 0; i < _parts.Count; i++)
        {
            float up = _parts.Up(i);
            bool shown = Mathf.Abs(up) <= Farthest;
            _parts.Shown(i).gameObject.SetActive(shown);
            if (_ropes[i] is not var (rope, foot)) continue;
            rope.gameObject.SetActive(shown);
            Vector3 level = foot - rope.localPosition, now = level + Vector3.up * up;
            rope.localRotation = Quaternion.FromToRotation(level, now);
            rope.localScale = Vector3.one * (now.magnitude / level.magnitude);
        }
    }
}

/// <summary>Progressive collider-free staging props (crates, barrel, small material pile) grounded beside non-yard stakes of a Road Construction Yard's road as materials arrive.</summary>
internal sealed class StakeStagingProps : MonoBehaviour
{
    private const float MaxGroundDelta = 1.5f;
    private readonly GroundedParts _parts = new();
    private GameObject? _propsRoot;
    private int _stakeIndex = -1;
    private int _stage;
    private string _material = string.Empty;
    private int _groundVersion;
    private Vector3 _lastPos;
    private float _lastYaw;

    internal void ClearProps()
    {
        if (_propsRoot != null)
        {
            UnityEngine.Object.Destroy(_propsRoot);
            _propsRoot = null;
        }
        _parts.Clear();
        _stage = 0;
        _material = string.Empty;
    }

    internal void Sync(int stakeIndex, int stage, string primaryMaterial)
    {
        string mat = primaryMaterial ?? string.Empty;
        bool rebuild = _propsRoot == null || _stakeIndex != stakeIndex || _stage != stage || !string.Equals(_material, mat, System.StringComparison.Ordinal);
        if (rebuild)
        {
            ClearProps();
            _stakeIndex = stakeIndex;
            _stage = stage;
            _material = mat;
            _propsRoot = new GameObject("StakeStagingProps");
            _propsRoot.transform.SetParent(transform, false);
            int ignoreRaycast = LayerMask.NameToLayer("Ignore Raycast");
            if (ignoreRaycast >= 0) _propsRoot.layer = ignoreRaycast;

            float side = (stakeIndex & 1) == 0 ? 1f : -1f;
            if (stage >= 1)
            {
                Vector2 off = new(side * 0.88f, 0.24f);
                GameObject? crate = RoadSuppliesComponent.SpawnStakeStagingProp(
                    _propsRoot.transform, new Vector3(off.x, 0f, off.y), stakeIndex * 37f + 14f, 0.56f,
                    "CargoCrate", "dvergrprops_crate");
                if (crate != null) _parts.Add(crate.transform, off);
            }
            if (stage >= 2)
            {
                Vector2 off = new(-side * 0.84f, -0.22f);
                GameObject? barrel = RoadSuppliesComponent.SpawnStakeStagingProp(
                    _propsRoot.transform, new Vector3(off.x, 0f, off.y), stakeIndex * -29f - 12f, 0.66f,
                    "barrell", "piece_chest_barrel", "piece_barrel", "CargoCrate");
                if (barrel != null) _parts.Add(barrel.transform, off);
            }
            if (stage >= 3)
            {
                Vector2 off = new(side * 1.18f, -0.48f);
                string pilePrefab = RoadSuppliesLayout.PilePrefabForMaterial(mat);
                if (string.Equals(pilePrefab, "piece_chest_wood", System.StringComparison.Ordinal))
                    pilePrefab = "stone_pile";
                GameObject? pile = RoadSuppliesComponent.SpawnStakeStagingProp(
                    _propsRoot.transform, new Vector3(off.x, 0f, off.y), stakeIndex * 53f + 21f, 0.56f,
                    pilePrefab, "stone_pile", "CargoCrate");
                if (pile != null) _parts.Add(pile.transform, off);
            }
        }

        Vector3 pos = transform.position;
        float yaw = transform.eulerAngles.y;
        bool moved = rebuild || pos != _lastPos || Mathf.Abs(Mathf.DeltaAngle(_lastYaw, yaw)) > 0.05f || _groundVersion != RouteGround.Version;
        if (!moved) return;
        _lastPos = pos;
        _lastYaw = yaw;
        _groundVersion = RouteGround.Version;
        if (!_parts.Stand(transform, (x, z) => RouteGround.AimedStake(new Vector2(x, z)).y)) return;
        for (int i = 0; i < _parts.Count; i++)
            _parts.Shown(i).gameObject.SetActive(Mathf.Abs(_parts.Up(i)) <= MaxGroundDelta);
    }

    private void OnDestroy()
    {
        if (_propsRoot != null) UnityEngine.Object.Destroy(_propsRoot);
        _propsRoot = null;
    }
}
