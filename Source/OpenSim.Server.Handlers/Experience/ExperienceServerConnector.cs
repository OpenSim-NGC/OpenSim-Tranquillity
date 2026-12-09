using Microsoft.Extensions.Logging;
using Nini.Config;
using OpenSim.Data;
using OpenSim.Framework;
using OpenSim.Server.Base;
using OpenSim.Services.Interfaces;
using OpenSim.Framework.ServiceAuth;
using OpenSim.Framework.Servers.HttpServer;
using OpenSim.Server.Handlers.Base;

namespace OpenSim.Server.Handlers.Experience;

public class ExperienceServiceConnector : ServiceConnector
{
    private static readonly ILogger m_log = LoggerProvider.CreateLogger(typeof(ExperienceServiceConnector));

    private IExperienceService m_ExperienceService;
    private string m_ConfigName = "ExperienceService";

    public ExperienceServiceConnector(IConfigSource config, IHttpServer server, string configName) :
            base(config, server, configName)
    {
        IConfig serverConfig = config.Configs[m_ConfigName];
        if (serverConfig == null)
            throw new Exception(String.Format("No section {0} in config file", m_ConfigName));

        string service = serverConfig.GetString("LocalServiceModule", String.Empty);

        if (service == String.Empty)
            throw new Exception("LocalServiceModule not present in ExperienceService config file ExperienceService section");

        // Only MySQL has an Experience store. On another database this is how the grid was set up, not a failure: say
        // so once and serve no experience requests, rather than let the service fail to load and serve them with none.
        string store = ServerUtils.GetStorageProvider(config, m_ConfigName);
        if (ServerUtils.HasPlugin<IExperienceData>(store) == false)
        {
            m_log.LogWarning("[EXPERIENCE SERVICE]: Experiences are not available: {Store} has no Experience store (only MySQL has one); experience requests are not served",
                store);
            return;
        }

        Object[] args = new Object[] { config };
        m_ExperienceService = ServerUtils.LoadPlugin<IExperienceService>(service, args);

        IServiceAuth auth = ServiceAuth.Create(config, m_ConfigName);

        server.AddStreamHandler(new ExperienceServerPostHandler(m_ExperienceService, auth));
    }
}
