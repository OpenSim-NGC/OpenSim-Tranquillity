/*
 * Copyright (c) Contributors, http://opensimulator.org/
 * See CONTRIBUTORS.TXT for a full list of copyright holders.
 *
 * Redistribution and use in source and binary forms, with or without
 * modification, are permitted provided that the following conditions are met:
 *     * Redistributions of source code must retain the above copyright
 *       notice, this list of conditions and the following disclaimer.
 *     * Redistributions in binary form must reproduce the above copyright
 *       notice, this list of conditions and the following disclaimer in the
 *       documentation and/or other materials provided with the distribution.
 *     * Neither the name of the OpenSimulator Project nor the
 *       names of its contributors may be used to endorse or promote products
 *       derived from this software without specific prior written permission.
 *
 * THIS SOFTWARE IS PROVIDED BY THE DEVELOPERS ``AS IS'' AND ANY
 * EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE IMPLIED
 * WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
 * DISCLAIMED. IN NO EVENT SHALL THE CONTRIBUTORS BE LIABLE FOR ANY
 * DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES
 * (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES;
 * LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND
 * ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT
 * (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE OF THIS
 * SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
 */

using System.Xml;
using System.Text.RegularExpressions;
using Nini.Config;

using Microsoft.Extensions.Logging;
using OpenSim.Framework;

namespace OpenSim.Framework.Console;

public class Commands : ICommands
{
//        private static readonly ILogger m_log = LoggerProvider.CreateLogger(MethodBase.GetCurrentMethod().DeclaringType);

    /// <summary>
    /// Encapsulates a command that can be invoked from the console
    /// </summary>
    private class CommandInfo
    {
        /// <value>
        /// The module from which this command comes
        /// </value>
        public string module;

        /// <value>
        /// Whether the module is shared
        /// </value>
        public bool shared;

        /// <value>
        /// Very short BNF description
        /// </value>
        public string help_text;

        /// <value>
        /// Longer one line help text
        /// </value>
        public string long_help;

        /// <value>
        /// Full descriptive help for this command
        /// </value>
        public string descriptive_help;

        /// <value>
        /// The method to invoke for this command
        /// </value>
        public List<CommandDelegate> fn;
    }

    public const string GeneralHelpText
        = "To enter an argument that contains spaces, surround the argument with double quotes.\nFor example, show object name \"My long object name\"\n";

    public const string ItemHelpText
        = @"For more information, type 'help all' to get a list of all commands,
              or type help <item>' where <item> is one of the following:";

    /// <value>
    /// Commands organized by keyword in a tree
    /// </value>
    private Dictionary<string, object> tree =
            new Dictionary<string, object>();

    /// <summary>
    /// Guards <see cref="tree"/> and the handler lists in it. A region that restarts registers its commands again
    /// from its own thread while the console may be finding or running a command. Handlers are not run under it.
    /// </summary>
    private readonly object m_treeLock = new object();

    /// <summary>
    /// Commands organized by module
    /// </summary>
    private Dictionary<string, List<CommandInfo>> m_modulesCommands = new Dictionary<string, List<CommandInfo>>();

    /// <summary>
    /// Get help for the given help string
    /// </summary>
    /// <param name="helpParts">Parsed parts of the help string.  If empty then general help is returned.</param>
    /// <returns></returns>
    public List<string> GetHelp(string[] cmd)
    {
        List<string> help = new List<string>();
        List<string> helpParts = new List<string>(cmd);

        // Remove initial help keyword
        helpParts.RemoveAt(0);

        help.Add(""); // Will become a newline.

        // General help
        if (helpParts.Count == 0)
        {
            help.Add(GeneralHelpText);
            help.Add(ItemHelpText);
            help.AddRange(CollectModulesHelp(tree));
        }
        else if (helpParts.Count == 1 && helpParts[0] == "all")
        {
            help.AddRange(CollectAllCommandsHelp());
        }
        else
        {
            help.AddRange(CollectHelp(helpParts));
        }

        help.Add(""); // Will become a newline.

        return help;
    }

    /// <summary>
    /// Collects the help from all commands and return in alphabetical order.
    /// </summary>
    /// <returns></returns>
    private List<string> CollectAllCommandsHelp()
    {
        List<string> help = new List<string>();

        lock (m_modulesCommands)
        {
            foreach (List<CommandInfo> commands in m_modulesCommands.Values)
            {
                var ourHelpText = commands.ConvertAll(c => string.Format("{0} - {1}", c.help_text, c.long_help));
                help.AddRange(ourHelpText);
            }
        }

        help.Sort();

        return help;
    }

    /// <summary>
    /// See if we can find the requested command in order to display longer help
    /// </summary>
    /// <param name="helpParts"></param>
    /// <returns></returns>
    private List<string> CollectHelp(List<string> helpParts)
    {
        string originalHelpRequest = string.Join(" ", helpParts.ToArray());
        List<string> help = new List<string>();

        // Check modules first to see if we just need to display a list of those commands
        if (TryCollectModuleHelp(originalHelpRequest, help))
        {
            help.Insert(0, ItemHelpText);
            return help;
        }

        lock (m_treeLock)
            return CollectCommandHelp(helpParts, originalHelpRequest, help);
    }

    private List<string> CollectCommandHelp(List<string> helpParts, string originalHelpRequest, List<string> help)
    {
        Dictionary<string, object> dict = tree;
        while (helpParts.Count > 0)
        {
            string helpPart = helpParts[0];

            if (!dict.ContainsKey(helpPart))
                break;

            //m_log.LogDebug(helpParts[0], "Found {0}");

            if (dict[helpPart] is Dictionary<string, Object>)
                dict = (Dictionary<string, object>)dict[helpPart];

            helpParts.RemoveAt(0);
        }

        // There was a command for the given help string
        if (dict.ContainsKey(String.Empty))
        {
            CommandInfo commandInfo = (CommandInfo)dict[String.Empty];
            help.Add(commandInfo.help_text);
            help.Add(commandInfo.long_help);

            string descriptiveHelp = commandInfo.descriptive_help;

            // If we do have some descriptive help then insert a spacing line before for readability.
            if (descriptiveHelp != string.Empty)
                help.Add(string.Empty);

            help.Add(commandInfo.descriptive_help);
        }
        else
        {
            help.Add(string.Format("No help is available for {0}", originalHelpRequest));
        }

        return help;
    }

    /// <summary>
    /// Try to collect help for the given module if that module exists.
    /// </summary>
    /// <param name="moduleName"></param>
    /// <param name="helpText">/param>
    /// <returns>true if there was the module existed, false otherwise.</returns>
    private bool TryCollectModuleHelp(string moduleName, List<string> helpText)
    {
        lock (m_modulesCommands)
        {
            foreach (string key in m_modulesCommands.Keys)
            {
                // Allow topic help requests to succeed whether they are upper or lowercase.
                if (moduleName.ToLower() == key.ToLower())
                {
                    List<CommandInfo> commands = m_modulesCommands[key];
                    var ourHelpText = commands.ConvertAll(c => string.Format("{0} - {1}", c.help_text, c.long_help));
                    ourHelpText.Sort();
                    helpText.AddRange(ourHelpText);

                    return true;
                }
            }

            return false;
        }
    }

    private List<string> CollectModulesHelp(Dictionary<string, object> dict)
    {
        lock (m_modulesCommands)
        {
            List<string> helpText = new List<string>(m_modulesCommands.Keys);
            helpText.Sort();
            return helpText;
        }
    }

//        private List<string> CollectHelp(Dictionary<string, object> dict)
//        {
//            List<string> result = new List<string>();
//
//            foreach (KeyValuePair<string, object> kvp in dict)
//            {
//                if (kvp.Value is Dictionary<string, Object>)
//                {
//                    result.AddRange(CollectHelp((Dictionary<string, Object>)kvp.Value));
//                }
//                else
//                {
//                    if (((CommandInfo)kvp.Value).long_help != String.Empty)
//                        result.Add(((CommandInfo)kvp.Value).help_text+" - "+
//                                ((CommandInfo)kvp.Value).long_help);
//                }
//            }
//            return result;
//        }

    /// <summary>
    /// Add a command to those which can be invoked from the console.
    /// </summary>
    /// <param name="module"></param>
    /// <param name="command"></param>
    /// <param name="help"></param>
    /// <param name="longhelp"></param>
    /// <param name="fn"></param>
    public void AddCommand(string module, bool shared, string command,
            string help, string longhelp, CommandDelegate fn)
    {
        AddCommand(module, shared, command, help, longhelp, String.Empty, fn);
    }

    /// <summary>
    /// Add a command to those which can be invoked from the console.
    /// </summary>
    /// <param name="module"></param>
    /// <param name="command"></param>
    /// <param name="help"></param>
    /// <param name="longhelp"></param>
    /// <param name="descriptivehelp"></param>
    /// <param name="fn"></param>
    public void AddCommand(string module, bool shared, string command,
            string help, string longhelp, string descriptivehelp,
            CommandDelegate fn)
    {
        string[] parts = Parser.Parse(command);
        CommandInfo info;

        lock (m_treeLock)
        {
            Dictionary<string, Object> current = tree;

            foreach (string part in parts)
            {
                if (current.ContainsKey(part))
                {
                    if (current[part] is Dictionary<string, Object>)
                        current = (Dictionary<string, Object>)current[part];
                    else
                        return;
                }
                else
                {
                    current[part] = new Dictionary<string, Object>();
                    current = (Dictionary<string, Object>)current[part];
                }
            }

            if (current.ContainsKey(String.Empty))
            {
                info = (CommandInfo)current[String.Empty];
                if (!info.shared && !info.fn.Contains(fn))
                    info.fn.Add(fn);

                return;
            }

            info = new CommandInfo();
            info.module = module;
            info.shared = shared;
            info.help_text = help;
            info.long_help = longhelp;
            info.descriptive_help = descriptivehelp;
            info.fn = new List<CommandDelegate>();
            info.fn.Add(fn);
            current[String.Empty] = info;
        }

        // Now add command to modules dictionary
        lock (m_modulesCommands)
        {
            List<CommandInfo> commands;
            if (m_modulesCommands.ContainsKey(module))
            {
                commands = m_modulesCommands[module];
            }
            else
            {
                commands = new List<CommandInfo>();
                m_modulesCommands[module] = commands;
            }

//                m_log.LogDebug("[COMMAND CONSOLE]: Adding to category {0} command {1}", module, command);
            commands.Add(info);
        }
    }

    public string[] FindNextOption(string[] cmd, bool term)
    {
        lock (m_treeLock)
            return FindNextOptionLocked(cmd, term);
    }

    private string[] FindNextOptionLocked(string[] cmd, bool term)
    {
        Dictionary<string, object> current = tree;

        int remaining = cmd.Length;

        foreach (string s in cmd)
        {
            remaining--;

            List<string> found = new List<string>();

            foreach (string opt in current.Keys)
            {
                if (remaining > 0 && opt == s)
                {
                    found.Clear();
                    found.Add(opt);
                    break;
                }
                if (opt.StartsWith(s))
                {
                    found.Add(opt);
                }
            }

            if (found.Count == 1 && (remaining != 0 || term))
            {
                current = (Dictionary<string, object>)current[found[0]];
            }
            else if (found.Count > 0)
            {
                return found.ToArray();
            }
            else
            {
                break;
//                    return new string[] {"<cr>"};
            }
        }

        if (current.Count > 1)
        {
            List<string> choices = new List<string>();

            bool addcr = false;
            foreach (string s in current.Keys)
            {
                if (s.Length == 0)
                {
                    CommandInfo ci = (CommandInfo)current[String.Empty];
                    if (ci.fn.Count != 0)
                        addcr = true;
                }
                else
                    choices.Add(s);
            }
            if (addcr)
                choices.Add("<cr>");
            return choices.ToArray();
        }

        if (current.ContainsKey(String.Empty))
            return new string[] { "Command help: "+((CommandInfo)current[String.Empty]).help_text};

        return new string[] { new List<string>(current.Keys)[0] };
    }

    private CommandInfo ResolveCommand(string[] cmd, out string[] result)
    {
        result = cmd;
        int index = -1;

        Dictionary<string, object> current = tree;

        foreach (string s in cmd)
        {
            index++;

            List<string> found = new List<string>();

            foreach (string opt in current.Keys)
            {
                if (opt == s)
                {
                    found.Clear();
                    found.Add(opt);
                    break;
                }
                if (opt.StartsWith(s))
                {
                    found.Add(opt);
                }
            }

            if (found.Count == 1)
            {
                result[index] = found[0];
                current = (Dictionary<string, object>)current[found[0]];
            }
            else if (found.Count > 0)
            {
                return null;
            }
            else
            {
                break;
            }
        }

        if (current.ContainsKey(String.Empty))
            return (CommandInfo)current[String.Empty];

        return null;
    }

    public bool HasCommand(string command)
    {
        string[] result;
        lock (m_treeLock)
            return ResolveCommand(Parser.Parse(command), out result) != null;
    }

    public string[] Resolve(string[] cmd)
    {
        string[] result;
        CommandDelegate[] handlers;
        string module;
        lock (m_treeLock)
        {
            CommandInfo ci = ResolveCommand(cmd, out result);
            if (ci == null || ci.fn.Count == 0)
                return new string[0];

            // Run a copy: a handler, or a region coming back from a restart, may register the command again.
            handlers = ci.fn.ToArray();
            module = ci.module;
        }

        foreach (CommandDelegate fn in handlers)
        {
            if (fn != null)
                fn(module, result);
            else
                return new string[0];
        }

        return result;
    }

    /// <summary>
    /// Takes a top-level command that is kept out of the help tree a server sends (help and quit) out of the
    /// tree, and returns it, or null when this console has not registered it. The console client registers
    /// help but not quit, so quit is often absent there.
    /// </summary>
    private CommandInfo TakeLocalCommand(string name)
    {
        if (!tree.TryGetValue(name, out object node) || node is not Dictionary<string, object> level)
            return null;

        level.TryGetValue(String.Empty, out object info);
        level.Remove(String.Empty);
        if (level.Count == 0)
            tree.Remove(name);

        return info as CommandInfo;
    }

    /// <summary>Puts back a command taken by <see cref="TakeLocalCommand"/>; does nothing when there was none.</summary>
    private void RestoreLocalCommand(string name, CommandInfo info)
    {
        if (info == null)
            return;

        if (!tree.TryGetValue(name, out object node) || node is not Dictionary<string, object> level)
        {
            level = new Dictionary<string, object>();
            tree[name] = level;
        }
        level[String.Empty] = info;
    }

    public XmlElement GetXml(XmlDocument doc)
    {
        lock (m_treeLock)
            return GetXmlLocked(doc);
    }

    private XmlElement GetXmlLocked(XmlDocument doc)
    {
        CommandInfo help = TakeLocalCommand("help");
        CommandInfo quit = TakeLocalCommand("quit");

        XmlElement root = doc.CreateElement("", "HelpTree", "");

        ProcessTreeLevel(tree, root, doc);

        RestoreLocalCommand("help", help);
        RestoreLocalCommand("quit", quit);

        return root;
    }

    private void ProcessTreeLevel(Dictionary<string, object> level, XmlElement xml, XmlDocument doc)
    {
        foreach (KeyValuePair<string, object> kvp in level)
        {
            if (kvp.Value is Dictionary<string, Object>)
            {
                XmlElement next = doc.CreateElement("", "Level", "");
                next.SetAttribute("Name", kvp.Key);

                xml.AppendChild(next);

                ProcessTreeLevel((Dictionary<string, object>)kvp.Value, next, doc);
            }
            else
            {
                CommandInfo c = (CommandInfo)kvp.Value;

                XmlElement cmd = doc.CreateElement("", "Command", "");

                XmlElement e;

                e = doc.CreateElement("", "Module", "");
                cmd.AppendChild(e);
                e.AppendChild(doc.CreateTextNode(c.module));

                e = doc.CreateElement("", "Shared", "");
                cmd.AppendChild(e);
                e.AppendChild(doc.CreateTextNode(c.shared.ToString()));

                e = doc.CreateElement("", "HelpText", "");
                cmd.AppendChild(e);
                e.AppendChild(doc.CreateTextNode(c.help_text));

                e = doc.CreateElement("", "LongHelp", "");
                cmd.AppendChild(e);
                e.AppendChild(doc.CreateTextNode(c.long_help));

                e = doc.CreateElement("", "Description", "");
                cmd.AppendChild(e);
                e.AppendChild(doc.CreateTextNode(c.descriptive_help));

                xml.AppendChild(cmd);
            }
        }
    }

    public void FromXml(XmlElement root, CommandDelegate fn)
    {
        lock (m_treeLock)
            FromXmlLocked(root, fn);
    }

    private void FromXmlLocked(XmlElement root, CommandDelegate fn)
    {
        CommandInfo help = TakeLocalCommand("help");
        CommandInfo quit = TakeLocalCommand("quit");

        tree.Clear();

        ReadTreeLevel(tree, root, fn);

        RestoreLocalCommand("help", help);
        RestoreLocalCommand("quit", quit);
    }

    private void ReadTreeLevel(Dictionary<string, object> level, XmlNode node, CommandDelegate fn)
    {
        Dictionary<string, object> next;
        string name;

        XmlNodeList nodeL = node.ChildNodes;
        XmlNodeList cmdL;
        CommandInfo c;

        foreach (XmlNode part in nodeL)
        {
            switch (part.Name)
            {
            case "Level":
                name = ((XmlElement)part).GetAttribute("Name");
                next = new Dictionary<string, object>();
                level[name] = next;
                ReadTreeLevel(next, part, fn);
                break;
            case "Command":
                cmdL = part.ChildNodes;
                c = new CommandInfo();
                foreach (XmlNode cmdPart in cmdL)
                {
                    switch (cmdPart.Name)
                    {
                    case "Module":
                        c.module = cmdPart.InnerText;
                        break;
                    case "Shared":
                        c.shared = Convert.ToBoolean(cmdPart.InnerText);
                        break;
                    case "HelpText":
                        c.help_text = cmdPart.InnerText;
                        break;
                    case "LongHelp":
                        c.long_help = cmdPart.InnerText;
                        break;
                    case "Description":
                        c.descriptive_help = cmdPart.InnerText;
                        break;
                    }
                }
                c.fn = new List<CommandDelegate>();
                c.fn.Add(fn);
                level[String.Empty] = c;
                break;
            }
        }
    }
}

public class Parser
{
    // If an unquoted portion ends with an element matching this regex
    // and the next element contains a space, then we have stripped
    // embedded quotes that should not have been stripped
    private static Regex optionRegex = new Regex("^--[a-zA-Z0-9-]+=$");

    public static string[] Parse(string text)
    {
        // A console reads null at the end of its input (stdin closed); that is no command.
        if (text == null)
            return new string[0];

        List<string> result = new List<string>();

        int index;

        string[] unquoted = text.Split(new char[] {'"'});

        for (index = 0 ; index < unquoted.Length ; index++)
        {
            if (index % 2 == 0)
            {
                string[] words = unquoted[index].Split();

                bool option = false;
                foreach (string w in words)
                {
                    if (w != String.Empty)
                    {
                        if (optionRegex.Match(w) == Match.Empty)
                            option = false;
                        else
                            option = true;
                        result.Add(w);
                    }
                }
                // The last item matched the regex, put the quotes back
                if (option)
                {
                    // If the line ended with it, don't do anything
                    if (index < (unquoted.Length - 1))
                    {
                        // Get and remove the option name
                        string optionText = result[result.Count - 1];
                        result.RemoveAt(result.Count - 1);

                        // Add the quoted value back
                        optionText += "\"" + unquoted[index + 1] + "\"";

                        // Push the result into our return array
                        result.Add(optionText);

                        // Skip the already used value
                        index++;
                    }
                }
            }
            else
            {
                result.Add(unquoted[index]);
            }
        }

        return result.ToArray();
    }
}

/// <summary>
/// A console that processes commands internally
/// </summary>
public class CommandConsole : ConsoleBase, ICommandConsole
{
    private static readonly ILogger s_log = LoggerProvider.CreateLogger<CommandConsole>();

    public event OnOutputDelegate OnOutput;
    public static event OnCntrCCelegate OnCntrC;

    public ICommands Commands { get; private set; }

    public CommandConsole(string defaultPrompt) : base(defaultPrompt)
    {
        Commands = new Commands();

        Commands.AddCommand(
            "Help", false, "help", "help [<item>]",
            "Display help on a particular command or on a list of commands in a category", Help);
    }

    private void Help(string module, string[] cmd)
    {
        List<string> help = Commands.GetHelp(cmd);

        foreach (string s in help)
            Output(s);
    }

    protected void FireOnOutput(string text)
    {
        OnOutput?.Invoke(text);
    }

    /// <inheritdoc/>
    public bool InputEnded { get; protected set; }

    /// <summary>
    /// Display a command prompt on the console and wait for user input
    /// </summary>
    public void Prompt()
    {
        string line = ReadLine(DefaultPrompt + "# ", true, true);

        if (!string.IsNullOrEmpty(line))
            Output("Invalid command");
    }

    /// <summary>
    /// Runs a command line typed at this console and returns the command as it was resolved, or an empty array when
    /// the line is not a command. A command that fails, as many do on a missing or bad argument, is reported in one
    /// warning (the stack trace at debug) and counts as run, so the prompt goes on.
    /// </summary>
    protected string[] RunTypedCommand(string commandLine)
    {
        string[] parts = Parser.Parse(commandLine);
        try
        {
            return Commands.Resolve(parts);
        }
        catch (Exception e)
        {
            Exception error = e is System.Reflection.TargetInvocationException && e.InnerException != null ? e.InnerException : e;
            s_log.LogWarning("[CONSOLE]: \"{0}\" failed: {1}", commandLine?.Trim(), error.Message);
            s_log.LogDebug(error, "[CONSOLE]: \"{0}\" failed", commandLine?.Trim());
            return parts.Length > 0 ? parts : new[] { commandLine };
        }
    }

    public void RunCommand(string cmd)
    {
        string[] parts = Parser.Parse(cmd);
        Commands.Resolve(parts);
    }

    public override string ReadLine(string p, bool isCommand, bool e)
    {
        System.Console.Write("{0}", p);
        string cmdinput = System.Console.ReadLine();

        // null is the end of the input (stdin closed, or /dev/null): nothing more will be read.
        if (cmdinput == null)
            InputEnded = true;

        if (isCommand)
        {
            string[] cmd = RunTypedCommand(cmdinput);

            if (cmd.Length != 0)
            {
                int i;

                for (i=0 ; i < cmd.Length ; i++)
                {
                    if (cmd[i].Contains(" "))
                        cmd[i] = "\"" + cmd[i] + "\"";
                }
                return String.Empty;
            }
        }
        return cmdinput;
    } 

    public virtual void ReadConfig(IConfigSource configSource)
    {
    }

    public virtual void SetCntrCHandler(OnCntrCCelegate handler)
    {
        if(OnCntrC == null)
        {
            OnCntrC += handler;
            System.Console.CancelKeyPress += CancelKeyPressed;
        }
    }

    protected static void CancelKeyPressed(object sender, ConsoleCancelEventArgs args)
    {
        if (OnCntrC != null && args.SpecialKey == ConsoleSpecialKey.ControlC)
        {
            OnCntrC?.Invoke();
            args.Cancel = false;
        }
    }

    protected static void LocalCancelKeyPressed()
    {
        OnCntrC?.Invoke();
    }
}
