/*
 * Created by SharpDevelop.
 * User: Peter Forstmeier
 * Date: 16.03.2014
 * Time: 17:57
 * 
 * To change this template use Tools | Options | Coding | Edit Standard Headers.
 */
using System;
using System.ComponentModel;
using System.ComponentModel.Design.Serialization;

namespace ICSharpCode.Reporting.Addin.Services
{
	/// <summary>
	/// Description of NameCreationService.
	/// </summary>
	public class NameCreationService: INameCreationService
	{
		public NameCreationService()
		{
		}

		string INameCreationService.CreateName(IContainer container, Type type)
		{
			// The first free number. Items of a report may have names of quite another kind.
			for (int i = 1; ; i++) {
				string name = type.Name + i;
				if (container.Components[name] == null)
					return name;
			}
		}
		
		bool INameCreationService.IsValidName(string name)
		{
			return true;
		}
		void INameCreationService.ValidateName(string name)
		{
			return;
		}
	}
}
