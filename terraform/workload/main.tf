locals {
  name = "employee-api-${var.environment}"
}

module "network" {
  source               = "../modules/network"
  name                 = local.name
  vpc_cidr             = var.vpc_cidr
  availability_zones   = slice(data.aws_availability_zones.available.names, 0, 2)
  public_subnet_cidrs  = var.public_subnet_cidrs
  private_subnet_cidrs = var.private_subnet_cidrs
  nat_gateway_count    = var.nat_gateway_count
  tags                 = var.tags
}

module "ecr" {
  source = "../modules/ecr"
  name   = "${local.name}/api"
  tags   = var.tags
}

module "eks" {
  source                       = "../modules/eks"
  name                         = local.name
  cluster_version              = var.cluster_version
  vpc_id                       = module.network.vpc_id
  private_subnet_ids           = module.network.private_subnet_ids
  endpoint_public_access_cidrs = var.cluster_endpoint_public_access_cidrs
  github_actions_role_arn      = var.github_actions_role_arn
  node_instance_types          = var.node_instance_types
  node_desired_size            = var.node_desired_size
  node_min_size                = var.node_min_size
  node_max_size                = var.node_max_size
  tags                         = var.tags
  depends_on                   = [aws_cloudwatch_log_group.eks]
}

module "database" {
  source                     = "../modules/database"
  name                       = local.name
  private_subnet_ids         = module.network.private_subnet_ids
  vpc_id                     = module.network.vpc_id
  eks_node_security_group_id = module.eks.node_security_group_id
  database_name              = var.database_name
  instance_class             = var.database_instance_class
  allocated_storage          = var.database_allocated_storage
  database_engine_version    = var.database_engine_version
  multi_az                   = var.database_multi_az
  backup_retention_period    = var.database_backup_retention_period
  deletion_protection        = var.database_deletion_protection
  final_snapshot_identifier  = var.database_final_snapshot_identifier
  tags                       = var.tags
}

data "aws_iam_policy_document" "api_assume_role" {
  statement {
    actions = ["sts:AssumeRole", "sts:TagSession"]
    principals {
      type        = "Service"
      identifiers = ["pods.eks.amazonaws.com"]
    }
    condition {
      test     = "StringEquals"
      variable = "aws:RequestTag/kubernetes-namespace"
      values   = ["default"]
    }
    condition {
      test     = "StringEquals"
      variable = "aws:RequestTag/kubernetes-service-account"
      values   = ["employee-api"]
    }
  }
}

resource "aws_iam_role" "api" {
  name               = "${local.name}-api"
  assume_role_policy = data.aws_iam_policy_document.api_assume_role.json
  tags               = var.tags
}

resource "aws_iam_role_policy" "api_secret" {
  name = "read-rds-credentials"
  role = aws_iam_role.api.id
  policy = jsonencode({
    Version = "2012-10-17"
    Statement = [{
      Effect   = "Allow"
      Action   = ["secretsmanager:GetSecretValue", "secretsmanager:DescribeSecret"]
      Resource = aws_secretsmanager_secret.app.arn
    }]
  })
}

resource "aws_iam_role" "migration" {
  name               = "${local.name}-migration"
  assume_role_policy = data.aws_iam_policy_document.migration_assume_role.json
  tags               = var.tags
}

data "aws_iam_policy_document" "migration_assume_role" {
  statement {
    actions = ["sts:AssumeRole", "sts:TagSession"]
    principals {
      type        = "Service"
      identifiers = ["pods.eks.amazonaws.com"]
    }
    condition {
      test     = "StringEquals"
      variable = "aws:RequestTag/kubernetes-namespace"
      values   = ["default"]
    }
    condition {
      test     = "StringEquals"
      variable = "aws:RequestTag/kubernetes-service-account"
      values   = ["employee-api-migrate"]
    }
  }
}

resource "aws_iam_role_policy" "migration_secrets" {
  name = "read-database-migration-secrets"
  role = aws_iam_role.migration.id
  policy = jsonencode({
    Version = "2012-10-17"
    Statement = [{
      Effect   = "Allow"
      Action   = ["secretsmanager:GetSecretValue", "secretsmanager:DescribeSecret"]
      Resource = [module.database.admin_secret_arn, aws_secretsmanager_secret.app.arn]
    }]
  })
}

resource "aws_eks_pod_identity_association" "api" {
  cluster_name    = module.eks.cluster_name
  namespace       = "default"
  service_account = "employee-api"
  role_arn        = aws_iam_role.api.arn
  depends_on      = [module.eks]
}

resource "aws_eks_pod_identity_association" "migration" {
  cluster_name    = module.eks.cluster_name
  namespace       = "default"
  service_account = "employee-api-migrate"
  role_arn        = aws_iam_role.migration.arn
  depends_on      = [module.eks]
}

resource "random_password" "app_database" {
  length  = 40
  special = false
}

resource "random_id" "app_secret_name" {
  byte_length = 4
}

resource "aws_secretsmanager_secret" "app" {
  name                    = "${local.name}/database/app-user-${random_id.app_secret_name.hex}"
  recovery_window_in_days = var.environment == "prod" ? 30 : 7
  tags                    = var.tags
}

resource "aws_secretsmanager_secret_version" "app" {
  secret_id = aws_secretsmanager_secret.app.id
  secret_string = jsonencode({
    host     = module.database.address
    port     = module.database.port
    dbname   = var.database_name
    username = "employee_app"
    password = random_password.app_database.result
  })
}

resource "aws_cloudwatch_log_group" "eks" {
  name              = "/aws/eks/${local.name}/cluster"
  retention_in_days = var.environment == "prod" ? 90 : 30
  tags              = var.tags
}
