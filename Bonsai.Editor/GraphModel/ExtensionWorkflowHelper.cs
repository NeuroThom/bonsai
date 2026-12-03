using System.Linq;
using Bonsai.Design;
using Bonsai.Expressions;

namespace Bonsai.Editor.GraphModel
{
    /// <summary>
    /// Provides the steps shared by every way of saving a group node as a workflow file and
    /// replacing it with a node which includes that file.
    /// </summary>
    static class ExtensionWorkflowHelper
    {
        /// <summary>
        /// Returns the path stored in the include node for the specified workflow file. The
        /// path is relative to the project folder when the file is inside it.
        /// </summary>
        public static string GetIncludePath(string fileName)
        {
            return PathConvert.GetProjectPath(fileName);
        }

        /// <summary>
        /// Returns whether the nested workflow of the group already includes the file it is
        /// about to be saved to, which would make the saved workflow include itself.
        /// </summary>
        public static bool IncludesItself(GroupWorkflowBuilder groupBuilder, string includePath)
        {
            return groupBuilder.Workflow.Descendants().Any(builder =>
                builder is IncludeWorkflowBuilder includeBuilder &&
                includeBuilder.Path == includePath);
        }

        /// <summary>
        /// Creates the workflow to be written to the file, from a copy of the nested workflow
        /// of the group node. The copy keeps the externalized properties of the group, and
        /// the description of the group becomes the description of the workflow.
        /// </summary>
        public static WorkflowBuilder CreateWorkflowBuilder(GraphNode groupNode)
        {
            var selectedElements = LayeredGraphExtensions.ToWorkflow(new[] { groupNode });
            var groupBuilder = (GroupWorkflowBuilder)selectedElements.Single().Value;
            var serializerWorkflowBuilder = new WorkflowBuilder(groupBuilder.Workflow);
            serializerWorkflowBuilder.Description = groupBuilder.Description;
            return serializerWorkflowBuilder;
        }
    }
}
