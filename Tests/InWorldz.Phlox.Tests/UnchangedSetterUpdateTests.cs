/* Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using InWorldz.Phlox.Types;
using OpenMetaverse;
using OpenSim.Framework;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Region.ScriptEngine.Shared.Api;
using OpenSim.Region.ScriptEngine.Shared.ScriptBase;
using OpenSim.Tests.Common;
using Phlox.ScriptEngine;
using Xunit;
using LSL_List = OpenSim.Region.ScriptEngine.Shared.LSL_Types.list;
using LSL_Vector = OpenSim.Region.ScriptEngine.Shared.LSL_Types.Vector3;
using LSL_Rotation = OpenSim.Region.ScriptEngine.Shared.LSL_Types.Quaternion;

namespace InWorldz.Phlox.Tests;

/// <summary>
/// A script that sets a value a prim already has changes nothing, so a viewer needs no update and the script needs no
/// changed event. Each case sets one value once, then sets the same value again and again, and counts what a viewer in
/// the region is sent and how many changed events the scene raises for the repeats. YEngine's LSL_Api runs the same
/// calls on the same prim as the reference. The repeat counts are asserted for Phlox: none where YEngine sends none.
/// </summary>
public class UnchangedSetterUpdateTests
{
    private const int Repeats = 5;
    private static readonly UUID Tex = UUID.Parse("5748decc-f629-461c-9a36-a35a221fe21f");

    private static int C(string name) => (int)typeof(ScriptBaseClass).GetField(name)!.GetRawConstantValue()!;

    private sealed record Case(string Name, Action<LSLSystemAPI, ApiCallRig> Phlox, Action<LSL_Api> YEngine);

    private static LSLList PL(params object[] items) => new LSLList(new List<object>(items));
    private static LSL_List YL(params object[] items) => new LSL_List(items);

    /// <summary>One llSetPrimitiveParams rule list, run by both engines.</summary>
    private static Case Rules(string name, params object[] rules) => new(name,
        (a, rig) => a.llSetPrimitiveParams(PL(rules)),
        y => y.llSetPrimitiveParams(YL(rules)));

    private static Case Direct(string name, Action<LSLSystemAPI> phlox, Action<LSL_Api> yengine) => new(name,
        (a, rig) => rig.Accounted(api => { phlox(api); return null; }), yengine);

    private static IEnumerable<Case> Cases()
    {
        int ALL = C("ALL_SIDES");
        var red = new Vector3(1f, 0f, 0f);
        yield return Direct("llSetColor face 0", a => a.llSetColor(red, 0), y => y.llSetColor(new LSL_Vector(1, 0, 0), 0));
        yield return Direct("llSetColor ALL_SIDES", a => a.llSetColor(red, ALL), y => y.llSetColor(new LSL_Vector(1, 0, 0), ALL));
        yield return Direct("llSetAlpha face 0", a => a.llSetAlpha(0.5f, 0), y => y.llSetAlpha(0.5, 0));
        yield return Direct("llSetAlpha ALL_SIDES", a => a.llSetAlpha(0.5f, ALL), y => y.llSetAlpha(0.5, ALL));
        yield return Direct("llSetText", a => a.llSetText("same", new Vector3(1, 1, 0), 1f), y => y.llSetText("same", new LSL_Vector(1, 1, 0), 1.0));
        yield return Direct("llSetTexture face 0", a => a.llSetTexture(Tex.ToString(), 0), y => y.llSetTexture(Tex.ToString(), 0));
        yield return Direct("llSetTexture ALL_SIDES", a => a.llSetTexture(Tex.ToString(), ALL), y => y.llSetTexture(Tex.ToString(), ALL));
        yield return Direct("llScaleTexture", a => a.llScaleTexture(2f, 2f, 0), y => y.llScaleTexture(2.0, 2.0, 0));
        yield return Direct("llOffsetTexture", a => a.llOffsetTexture(0.25f, 0.25f, 0), y => y.llOffsetTexture(0.25, 0.25, 0));
        yield return Direct("llRotateTexture", a => a.llRotateTexture(0.5f, 0), y => y.llRotateTexture(0.5, 0));
        yield return Direct("llSetTextureAnim", a => a.llSetTextureAnim(C("ANIM_ON") | C("LOOP"), 0, 2, 2, 0f, 4f, 1f),
            y => y.llSetTextureAnim(C("ANIM_ON") | C("LOOP"), 0, 2, 2, 0.0, 4.0, 1.0));
        yield return Direct("llSetScale", a => a.llSetScale(new Vector3(2, 2, 2)), y => y.llSetScale(new LSL_Vector(2, 2, 2)));
        yield return Direct("llSetPos", a => a.llSetPos(new Vector3(130, 130, 30)), y => y.llSetPos(new LSL_Vector(130, 130, 30)));
        yield return Direct("llSetRot", a => a.llSetRot(Quaternion.CreateFromEulers(0, 0, 1f)),
            y => { var q = Quaternion.CreateFromEulers(0, 0, 1f); y.llSetRot(new LSL_Rotation(q.X, q.Y, q.Z, q.W)); });

        yield return Rules("PRIM_COLOR face 0", C("PRIM_COLOR"), 0, red, 1f);
        yield return Rules("PRIM_COLOR ALL_SIDES", C("PRIM_COLOR"), ALL, red, 1f);
        yield return Rules("PRIM_TEXTURE", C("PRIM_TEXTURE"), 0, Tex.ToString(), new Vector3(1, 1, 0), new Vector3(0, 0, 0), 0f);
        yield return Rules("PRIM_GLOW", C("PRIM_GLOW"), 0, 0.5f);
        yield return Rules("PRIM_FULLBRIGHT", C("PRIM_FULLBRIGHT"), 0, 1);
        yield return Rules("PRIM_BUMP_SHINY", C("PRIM_BUMP_SHINY"), 0, 1, 2);
        yield return Rules("PRIM_TEXGEN", C("PRIM_TEXGEN"), 0, 1);
        yield return Rules("PRIM_ALPHA_MODE", C("PRIM_ALPHA_MODE"), 0, 1, 128);
        yield return Rules("PRIM_MATERIAL", C("PRIM_MATERIAL"), 0);
        yield return Rules("PRIM_TEXT", C("PRIM_TEXT"), "same", new Vector3(1, 1, 0), 1f);
        yield return Rules("PRIM_SIZE", C("PRIM_SIZE"), new Vector3(2, 2, 2));
        yield return Rules("PRIM_POSITION", C("PRIM_POSITION"), new Vector3(130, 130, 30));
        yield return Rules("PRIM_ROTATION", C("PRIM_ROTATION"), Quaternion.CreateFromEulers(0, 0, 1f));
        yield return Rules("PRIM_CLICK_ACTION", C("PRIM_CLICK_ACTION"), 1);
        yield return Rules("PRIM_FLEXIBLE", C("PRIM_FLEXIBLE"), 1, 2, 0.3f, 0.4f, 0.5f, 0.6f, new Vector3(0, 0, 0));
        yield return Rules("PRIM_POINT_LIGHT", C("PRIM_POINT_LIGHT"), 1, new Vector3(1, 1, 1), 1f, 10f, 0.5f);
        yield return Rules("PRIM_OMEGA", C("PRIM_OMEGA"), new Vector3(0, 0, 1), 1f, 1f);
        yield return Rules("PRIM_NAME", C("PRIM_NAME"), "same name");
        yield return Rules("PRIM_DESC", C("PRIM_DESC"), "same desc");
        yield return Rules("PRIM_SLICE", C("PRIM_SLICE"), new Vector3(0.1f, 0.9f, 0));
        yield return Rules("PRIM_TYPE box", C("PRIM_TYPE"), C("PRIM_TYPE_BOX"), 0, new Vector3(0, 1, 0), 0.2f,
            new Vector3(0, 0, 0), new Vector3(1, 1, 0), new Vector3(0, 0, 0));
        yield return Rules("PRIM_PROJECTOR", C("PRIM_PROJECTOR"), Tex.ToString(), 1.5f, 2f, 0.1f);
        yield return Rules("PRIM_REFLECTION_PROBE", C("PRIM_REFLECTION_PROBE"), 1, 1f, 5f, 1);
        yield return Rules("PRIM_PHYSICS_SHAPE_TYPE", C("PRIM_PHYSICS_SHAPE_TYPE"), 1);
        yield return Rules("PRIM_CAST_SHADOWS", C("PRIM_CAST_SHADOWS"), 0);
    }

    /// <summary>Updates the viewer was sent for the prim, and changed events for the prim, over the repeats of one call.</summary>
    private static (int Updates, int Changed, string Note) Run(ApiCallRig rig, LSL_Api y, TestClient viewer, Case c, bool phlox)
    {
        SceneObjectPart prim = rig.H.Prim;
        int updates = 0, changed = 0;
        bool counting = false;
        viewer.OnReceivedEntityUpdate += (e, f) => { if (counting && e == prim) updates++; };
        rig.H.Scene.EventManager.OnScriptChangedEvent += (id, change, data) => { if (counting && id == prim.LocalId) changed++; };

        void Apply()
        {
            if (phlox) c.Phlox(rig.Api, rig); else c.YEngine(y);
            prim.SendScheduledUpdates(OpenSim.Framework.Util.GetTimeStampMS() + 1000);
        }

        try
        {
            Apply();                                  // the first call may change the prim
            counting = true;
            for (int i = 0; i < Repeats; i++) Apply(); // the same value again
            return (updates, changed, "");
        }
        catch (Exception ex)
        {
            return (updates, changed, "THREW " + ex.GetType().Name + ": " + ex.Message.Split('\n')[0]);
        }
        finally { counting = false; }
    }

    private static Dictionary<string, (int pu, int pc, string pn, int yu, int yc, string yn)> MeasureAll()
    {
        var result = new Dictionary<string, (int, int, string, int, int, string)>();
        foreach (Case c in Cases())
        {
            // A fresh region for each case and engine: every case starts from a prim nothing has touched.
            (int u, int ch, string n) p, y;
            using (var rig = new ApiCallRig(source: "default { changed(integer c) { } state_entry() { } }"))
            {
                var avatar = rig.AddAvatar();
                p = Run(rig, null, (TestClient)avatar.ControllingClient, c, true);
            }
            using (var rig = new ApiCallRig(source: "default { changed(integer c) { } state_entry() { } }", withYEngine: true))
            {
                var avatar = rig.AddAvatar();
                var item = TaskInventoryHelpers.AddScript(rig.H.Scene.AssetService, rig.H.Prim, UUID.Random(), UUID.Random(), "yengine-api", "default { }");
                var api = new LSL_Api();
                api.Initialize(rig.H.YEngine, rig.H.Prim, item);
                y = Run(rig, api, (TestClient)avatar.ControllingClient, c, false);
            }
            result[c.Name] = (p.u, p.ch, p.n, y.u, y.ch, y.n);
        }
        return result;
    }

    /// <summary>Setters where YEngine sends nothing for a repeat of a value and Phlox must send nothing too.</summary>
    public static TheoryData<string> YEngineSendsNothing => new()
    {
        "llSetColor face 0", "llSetColor ALL_SIDES", "PRIM_COLOR face 0", "PRIM_COLOR ALL_SIDES",
        "llSetScale", "PRIM_SIZE", "PRIM_MATERIAL", "PRIM_CLICK_ACTION",
    };

    [Theory]
    [MemberData(nameof(YEngineSendsNothing))]
    public void RepeatingAValueSendsNoUpdateAndRaisesNoChangedEvent(string setter)
    {
        Case c = Cases().Single(x => x.Name == setter);
        using var rig = new ApiCallRig(source: "default { changed(integer c) { } state_entry() { } }");
        var avatar = rig.AddAvatar();

        var (updates, changed, note) = Run(rig, null, (TestClient)avatar.ControllingClient, c, true);

        Assert.Equal("", note);
        Assert.Equal(0, updates);
        Assert.Equal(0, changed);
    }

    /// <summary>The first call of each of these changes the prim, and a viewer is sent that change.</summary>
    [Theory]
    [MemberData(nameof(YEngineSendsNothing))]
    public void ChangingAValueStillSendsAnUpdate(string setter)
    {
        Case c = Cases().Single(x => x.Name == setter);
        using var rig = new ApiCallRig(source: "default { changed(integer c) { } state_entry() { } }");
        var avatar = rig.AddAvatar();
        int updates = 0;
        ((TestClient)avatar.ControllingClient).OnReceivedEntityUpdate += (e, f) => { if (e == rig.H.Prim) updates++; };

        c.Phlox(rig.Api, rig);
        rig.H.Prim.SendScheduledUpdates(OpenSim.Framework.Util.GetTimeStampMS() + 1000);

        Assert.True(updates >= 1, setter + " changed the prim and no viewer was sent an update");
    }

    [Fact]
    public void MeasureRepeatsOfAnUnchangedValue()
    {
        var all = MeasureAll();
        var sb = new StringBuilder();
        sb.AppendLine($"setter\tphlox updates/{Repeats}\tphlox changed\tyengine updates/{Repeats}\tyengine changed\tnotes");
        foreach (var kv in all)
            sb.AppendLine($"{kv.Key}\t{kv.Value.pu}\t{kv.Value.pc}\t{kv.Value.yu}\t{kv.Value.yc}\t{kv.Value.pn} {kv.Value.yn}".TrimEnd());
        string path = Environment.GetEnvironmentVariable("UPDATE1_OUT");
        if (!string.IsNullOrEmpty(path)) System.IO.File.WriteAllText(path, sb.ToString());
        Assert.NotEmpty(all);
    }
}
