output "cluster_name" { value = aws_eks_cluster.this.name }
output "cluster_endpoint" { value = aws_eks_cluster.this.endpoint }
output "node_role_arn" { value = aws_iam_role.node.arn }
output "cluster_role_arn" { value = aws_iam_role.cluster.arn }
output "node_security_group_id" { value = aws_eks_cluster.this.vpc_config[0].cluster_security_group_id }
