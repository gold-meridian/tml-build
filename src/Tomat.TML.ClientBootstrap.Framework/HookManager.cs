using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading.Tasks;
using MonoMod.Cil;
using MonoMod.RuntimeDetour;

namespace Tomat.TML.ClientBootstrap.Framework;

public sealed class HookManager : IDisposable
{
    private readonly List<Action> applications = [];
    private readonly List<IDisposable> hooks = [];
    private bool applied;

    public void Add(MethodBase method, Delegate hook)
    {
        ValidateTarget(method);

        var detour = new Hook(method, hook, applyByDefault: false);
        {
            hooks.Add(detour);
            applications.Add(detour.Apply);
        }
    }

    public void Modify(MethodBase method, ILContext.Manipulator editCallback)
    {
        ValidateTarget(method);

        var edit = new ILHook(method, editCallback, applyByDefault: false);
        {
            hooks.Add(edit);
            applications.Add(edit.Apply);
        }
    }

    public void Apply(bool inParallel)
    {
        if (applied)
        {
            throw new InvalidOperationException("Cannot apply hooks after manager has applied once; create a new instance.");
        }

        applied = true;

        if (inParallel)
        {
            Parallel.Invoke([.. applications]);
        }
        else
        {
            foreach (var apply in applications)
            {
                apply();
            }
        }
    }

    public void Dispose()
    {
        applied = true;
        applications.Clear();

        var failures = default(List<Exception>);
        for (var i = hooks.Count - 1; i >= 0; i--)
        {
            try
            {
                hooks[i].Dispose();
            }
            catch (Exception e)
            {
                (failures ??= []).Add(e);
            }
        }

        hooks.Clear();

        if (failures is not null)
        {
            throw new AggregateException(failures);
        }
    }

    private void ValidateTarget(MethodBase method)
    {
        if (applied)
        {
            throw new InvalidOperationException("Cannot add hooks after manager has applied once; create a new instance.");
        }

        if (method is null)
        {
            throw new MissingMethodException("The hook target was not found. Check the plugin's supported tModLoader version.");
        }
    }
}
