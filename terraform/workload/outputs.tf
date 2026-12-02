output "eks_cluster_name" {
  value       = module.eks.cluster_name
  description = "EKS cluster name used by the deployment workflow."
}
output "eks_cluster_endpoint" { value = module.eks.cluster_endpoint }
output "ecr_repository_url" {
  value       = module.ecr.repository_url
  description = "ECR repository URL consumed by the image build job."
}
output "aws_region" { value = var.aws_region }
output "github_actions_role_arn" { value = var.github_actions_role_arn }
output "eks_cluster_role_arn" { value = module.eks.cluster_role_arn }
output "eks_node_role_arn" { value = module.eks.node_role_arn }
output "api_pod_role_arn" { value = aws_iam_role.api.arn }
output "migration_pod_role_arn" { value = aws_iam_role.migration.arn }
output "database_secret_arn" {
  value       = aws_secretsmanager_secret.app.arn
  description = "Application database credentials secret; value is never output."
}
output "database_admin_secret_arn" { value = module.database.admin_secret_arn }
output "database_name" { value = var.database_name }
