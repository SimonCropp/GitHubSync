/// <summary>
/// Shares a gateway, and so everything it has already retrieved, between all usages of the same credentials.
/// </summary>
class GatewayCache(Action<string> log) :
    IDisposable
{
    Dictionary<ICredentials, IGitProviderGateway> gateways = new();

    public IGitProviderGateway Get(ICredentials credentials)
    {
        if (!gateways.TryGetValue(credentials, out var gateway))
        {
            gateway = credentials.CreateGateway(null, log);
            gateways.Add(credentials, gateway);
        }

        return gateway;
    }

    public void Dispose()
    {
        foreach (var gateway in gateways.Values)
        {
            gateway.Dispose();
        }
    }
}
