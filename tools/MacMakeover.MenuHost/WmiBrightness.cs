using System.Runtime.InteropServices;

namespace MacMakeover.MenuHost;

internal static class WmiBrightness
{
    internal static int? ReadPercent(CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested) return null;
        object? locator = null;
        object? service = null;
        object? instances = null;
        try
        {
            var locatorType = Type.GetTypeFromProgID("WbemScripting.SWbemLocator");
            if (locatorType is null) return null;
            locator = Activator.CreateInstance(locatorType);
            if (locator is null) return null;
            dynamic dynLocator = locator;
            service = dynLocator.ConnectServer(".", @"root\wmi");
            dynamic dynService = service;
            instances = dynService.InstancesOf("WmiMonitorBrightness");
            foreach (object item in (System.Collections.IEnumerable)instances)
            {
                object? currentItem = item;
                object? props = null;
                object? prop = null;
                try
                {
                    if (cancellationToken.IsCancellationRequested) return null;
                    dynamic dynItem = currentItem;
                    props = dynItem.Properties_;
                    dynamic dynProps = props;
                    prop = dynProps.Item("CurrentBrightness");
                    dynamic dynProp = prop;
                    object? rawValue = dynProp.Value;
                    if (rawValue is not null)
                    {
                        return Math.Clamp(Convert.ToInt32(rawValue, System.Globalization.CultureInfo.InvariantCulture), 0, 100);
                    }
                }
                finally
                {
                    ReleaseCom(ref prop);
                    ReleaseCom(ref props);
                    ReleaseCom(ref currentItem);
                }
            }
            return null;
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or ArgumentException or System.Reflection.TargetInvocationException)
        {
            Program.Log("ReadBrightness failed: " + ex.Message);
            return null;
        }
        finally
        {
            ReleaseCom(ref instances);
            ReleaseCom(ref service);
            ReleaseCom(ref locator);
        }
    }

    internal static void SetPercent(int percent)
    {
        percent = Math.Clamp(percent, 0, 100);
        object? locator = null;
        object? service = null;
        object? methodsClass = null;
        object? methods = null;
        object? method = null;
        object? inParamsTemplate = null;
        object? instances = null;
        try
        {
            var locatorType = Type.GetTypeFromProgID("WbemScripting.SWbemLocator");
            if (locatorType is null) throw new InvalidOperationException("WbemScripting.SWbemLocator is unavailable.");
            locator = Activator.CreateInstance(locatorType) ?? throw new InvalidOperationException("Could not create SWbemLocator.");
            dynamic dynLocator = locator;
            service = dynLocator.ConnectServer(".", @"root\wmi");
            dynamic dynService = service;
            methodsClass = dynService.Get("WmiMonitorBrightnessMethods");
            dynamic dynClass = methodsClass;
            methods = dynClass.Methods_;
            dynamic dynMethods = methods;
            method = dynMethods.Item("WmiSetBrightness");
            dynamic dynMethod = method;
            inParamsTemplate = dynMethod.InParameters;
            instances = dynService.InstancesOf("WmiMonitorBrightnessMethods");
            foreach (object item in (System.Collections.IEnumerable)instances)
            {
                object? currentItem = item;
                object? inParams = null;
                object? props = null;
                object? brightnessProp = null;
                object? timeoutProp = null;
                object? outParams = null;
                try
                {
                    dynamic dynTemplate = inParamsTemplate;
                    inParams = dynTemplate.SpawnInstance_(0);
                    dynamic dynIn = inParams;
                    props = dynIn.Properties_;
                    dynamic dynProps = props;
                    brightnessProp = dynProps.Item("Brightness");
                    timeoutProp = dynProps.Item("Timeout");
                    ((dynamic)brightnessProp).Value = (byte)percent;
                    ((dynamic)timeoutProp).Value = 1;
                    dynamic dynItem = currentItem;
                    outParams = dynItem.ExecMethod_("WmiSetBrightness", inParams);
                }
                finally
                {
                    ReleaseCom(ref outParams);
                    ReleaseCom(ref timeoutProp);
                    ReleaseCom(ref brightnessProp);
                    ReleaseCom(ref props);
                    ReleaseCom(ref inParams);
                    ReleaseCom(ref currentItem);
                }
            }
        }
        finally
        {
            ReleaseCom(ref instances);
            ReleaseCom(ref inParamsTemplate);
            ReleaseCom(ref method);
            ReleaseCom(ref methods);
            ReleaseCom(ref methodsClass);
            ReleaseCom(ref service);
            ReleaseCom(ref locator);
        }
    }

    private static void ReleaseCom(ref object? instance)
    {
        if (instance is null) return;
        try
        {
            if (Marshal.IsComObject(instance)) Marshal.FinalReleaseComObject(instance);
        }
        catch
        {
            // Ignore cleanup errors when WMI has already torn down the proxy.
        }
        finally
        {
            instance = null;
        }
    }
}
