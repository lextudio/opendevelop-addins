// Copyright (c) 2014 AlphaSierraPapa for the SharpDevelop Team
// 
// Permission is hereby granted, free of charge, to any person obtaining a copy of this
// software and associated documentation files (the "Software"), to deal in the Software
// without restriction, including without limitation the rights to use, copy, modify, merge,
// publish, distribute, sublicense, and/or sell copies of the Software, and to permit persons
// to whom the Software is furnished to do so, subject to the following conditions:
// 
// The above copyright notice and this permission notice shall be included in all copies or
// substantial portions of the Software.
// 
// THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED,
// INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR
// PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE
// FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR
// OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER
// DEALINGS IN THE SOFTWARE.

using System.Collections.Generic;
using System.Xml;
using System.Xml.Linq;
using ICSharpCode.CppBinding.Project;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Project;

namespace ICSharpCode.CppBinding
{
	/// <summary>
	/// Description of CppProjectBinding.
	/// </summary>
	public class CppProjectBinding : IProjectBinding
	{
		public const string LanguageName = "C++";
		
		public string Language {
			get {
				return LanguageName;
			}
		}

//		public readonly static CppLanguageProperties LanguageProperties = new CppLanguageProperties();

		public IProject LoadProject(ProjectLoadInformation info) {
			RequireBuildTools();
			UseOwnPlatforms(info);
			return new CppProject(info);
		}

		/// <summary>
		/// A solution that says nothing about the project gives it its own platform, mostly Any CPU, for which MSBuild finds no
		/// configuration in a C++ project.
		/// </summary>
		static void UseOwnPlatforms(ProjectLoadInformation info)
		{
			IReadOnlyList<string> platforms;
			try {
				platforms = CppPlatforms.Read(XDocument.Load(info.FileName));
			} catch (XmlException) {
				return; // MSBuild reports what is wrong with the file.
			}
			foreach (string configuration in info.Solution.ConfigurationNames) {
				foreach (string platform in info.Solution.PlatformNames) {
					var solutionConfiguration = new ConfigurationAndPlatform(configuration, platform);
					var projectConfiguration = info.ConfigurationMapping.GetProjectConfiguration(solutionConfiguration);
					string own = CppPlatforms.Choose(platforms, projectConfiguration.Platform);
					if (own != null && own != projectConfiguration.Platform)
						info.ConfigurationMapping.SetProjectConfiguration(solutionConfiguration, new ConfigurationAndPlatform(projectConfiguration.Configuration, own));
				}
			}
			info.ActiveProjectConfiguration = info.ConfigurationMapping.GetProjectConfiguration(info.Solution.ActiveConfiguration);
		}

		/// <summary>Without the C++ tools the project cannot even be read: its imports are theirs.</summary>
		static void RequireBuildTools()
		{
			if (CppBuildTools.Find() == null)
				throw new ProjectLoadException(SD.ResourceService.GetString("ICSharpCode.CppBinding.BuildToolsNotFound"));
		}

		public IProject CreateProject(ProjectCreateInformation info) {
			RequireBuildTools();
			info.ActiveProjectConfiguration = new ConfigurationAndPlatform("Debug", "Win32");
			return new CppProject(info);
		}
		
		public bool HandlingMissingProject {
			get { 
				return false; 
			}
		}
	}
}
